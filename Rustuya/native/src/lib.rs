//! C ABI over `rustuya`, called from C# through P/Invoke (see src/Rustuya/Native.cs).
//!
//! Conventions:
//! * Every fallible function returns a status code (`OK` is 0) and, on failure,
//!   writes an error message to `err`.
//! * Strings are NUL-terminated UTF-8. Strings returned through an out pointer
//!   are owned by the caller and must go back to `rustuya_free_string`.
//! * All calls block the calling thread; none may be made from a callback.
//! * A handle may be used from several threads, but must not be freed while
//!   another call is using it. The C# side guarantees that with SafeHandle.

use std::ffi::{CStr, CString, c_char, c_void};
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::sync::{Mutex, OnceLock, PoisonError};
use std::time::Duration;

use rustuya::tokio::{
    CommandType, ConnectionState, Device, DeviceType, Discovery, Event, LinkFailure, Listener,
    Message, TuyaError, Value, Version,
};
use tokio::runtime::Runtime;
use tokio::sync::watch;

/// The licenses ask to come along with every copy, so this DLL carries them. They
/// are exported because the linker would drop them as unused otherwise.
#[unsafe(no_mangle)]
pub static RUSTUYA_LICENSE: [u8; include_bytes!("../../LICENSE.md").len()] =
    *include_bytes!("../../LICENSE.md");
#[unsafe(no_mangle)]
pub static RUSTUYA_THIRD_PARTY_NOTICES: [u8; include_bytes!("../../THIRD-PARTY-NOTICES.txt")
    .len()] = *include_bytes!("../../THIRD-PARTY-NOTICES.txt");

const OK: i32 = 0;
const ERR_ARGUMENT: i32 = 1;
const ERR_TIMEOUT: i32 = 2;
const ERR_AUTH: i32 = 3;
const ERR_CLOSED: i32 = 4;
const ERR_IO: i32 = 5;
const ERR_PROTOCOL: i32 = 6;
const ERR_INTERNAL: i32 = 7;

const EVENT_NONE: i32 = 0;
const EVENT_MESSAGE: i32 = 1;
const EVENT_CONNECTED: i32 = 2;
const EVENT_DISCONNECTED: i32 = 3;
const EVENT_LAGGED: i32 = 4;

struct Failure(i32, String);

impl From<TuyaError> for Failure {
    fn from(e: TuyaError) -> Self {
        let code = match &e {
            TuyaError::Core(c) if c.is_auth_failure() => ERR_AUTH,
            TuyaError::Core(_) | TuyaError::NotJson => ERR_PROTOCOL,
            TuyaError::Timeout => ERR_TIMEOUT,
            TuyaError::Closed => ERR_CLOSED,
            TuyaError::Config(_) => ERR_ARGUMENT,
            TuyaError::Io(_) | TuyaError::Disconnected => ERR_IO,
            _ => ERR_INTERNAL,
        };
        Failure(code, e.to_string())
    }
}

type Res<T> = Result<T, Failure>;

fn bad_arg(message: impl Into<String>) -> Failure {
    Failure(ERR_ARGUMENT, message.into())
}

fn runtime() -> Res<&'static Runtime> {
    static RT: OnceLock<Result<Runtime, String>> = OnceLock::new();
    RT.get_or_init(|| {
        tokio::runtime::Builder::new_multi_thread()
            .worker_threads(2)
            .thread_name("rustuya")
            .enable_all()
            .build()
            .map_err(|e| e.to_string())
    })
    .as_ref()
    .map_err(|e| Failure(ERR_INTERNAL, format!("could not start runtime: {e}")))
}

fn to_c(s: &str) -> *mut c_char {
    // Device payloads are untrusted; an interior NUL would truncate the string.
    CString::new(s.replace('\0', "")).unwrap_or_default().into_raw()
}

/// Runs `f`, turning errors and panics into a status code plus message.
fn guard(err: *mut *mut c_char, f: impl FnOnce() -> Res<()>) -> i32 {
    let failure = match catch_unwind(AssertUnwindSafe(f)) {
        Ok(Ok(())) => return OK,
        Ok(Err(e)) => e,
        Err(_) => Failure(ERR_INTERNAL, "internal panic in rustuya".into()),
    };
    if !err.is_null() {
        unsafe { *err = to_c(&failure.1) };
    }
    failure.0
}

unsafe fn opt_str<'a>(p: *const c_char, name: &str) -> Res<Option<&'a str>> {
    if p.is_null() {
        return Ok(None);
    }
    unsafe { CStr::from_ptr(p) }
        .to_str()
        .map(Some)
        .map_err(|_| bad_arg(format!("{name} is not valid UTF-8")))
}

unsafe fn req_str<'a>(p: *const c_char, name: &str) -> Res<&'a str> {
    unsafe { opt_str(p, name) }?.ok_or_else(|| bad_arg(format!("{name} is required")))
}

unsafe fn handle<'a, T>(p: *const T) -> Res<&'a T> {
    unsafe { p.as_ref() }.ok_or_else(|| bad_arg("null handle"))
}

fn millis(ms: u32) -> Duration {
    Duration::from_millis(ms.into())
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_free_string(s: *mut c_char) {
    if !s.is_null() {
        drop(unsafe { CString::from_raw(s) });
    }
}

// -- discovery ---------------------------------------------------------------

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_discovery_new(
    out: *mut *mut Discovery,
    err: *mut *mut c_char,
) -> i32 {
    guard(err, || {
        let _rt = runtime()?.enter();
        let disco = Discovery::new()?;
        unsafe { *out = Box::into_raw(Box::new(disco)) };
        Ok(())
    })
}

/// Called once per device, on the thread that called `rustuya_discovery_scan`.
/// `version` and `product_key` may be null. The strings die with the callback.
type ScanCallback = extern "C" fn(
    ctx: *mut c_void,
    id: *const c_char,
    ip: *const c_char,
    version: *const c_char,
    product_key: *const c_char,
);

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_discovery_scan(
    disco: *const Discovery,
    timeout_ms: u32,
    callback: ScanCallback,
    ctx: *mut c_void,
    err: *mut *mut c_char,
) -> i32 {
    guard(err, || {
        let disco = unsafe { handle(disco) }?;
        runtime()?.block_on(disco.scan(millis(timeout_ms)));
        // `scan` only reports new or changed devices. `known` also has those that
        // an earlier scan on this handle already found.
        let c = |s: &str| CString::new(s.replace('\0', "")).unwrap_or_default();
        for info in disco.known() {
            let id = c(&info.id);
            let ip = c(&info.ip.to_string());
            let version = info.version.map(|v| c(v.as_str()));
            let product = info.product_key.as_deref().map(c);
            let ptr = |s: &Option<CString>| s.as_ref().map_or(std::ptr::null(), |s| s.as_ptr());
            callback(ctx, id.as_ptr(), ip.as_ptr(), ptr(&version), ptr(&product));
        }
        Ok(())
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_discovery_free(disco: *mut Discovery) {
    if !disco.is_null() {
        let _ = catch_unwind(AssertUnwindSafe(|| {
            let disco = unsafe { Box::from_raw(disco) };
            if let Ok(rt) = runtime() {
                rt.block_on(disco.close());
            }
        }));
    }
}

// -- device ------------------------------------------------------------------

pub struct DeviceHandle {
    device: Device,
    /// Whether status queries go out in the device22 dialect (see `get_status`).
    device22: bool,
    events: Mutex<Events>,
}

struct Events {
    listener: Listener,
    state: watch::Receiver<ConnectionState>,
}

/// Starts connecting in the background and returns at once. `address`, `version`,
/// `device_type` and `disco` may be null; a missing address or version is looked
/// up through `disco`.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_device_connect(
    id: *const c_char,
    local_key: *const c_char,
    address: *const c_char,
    port: u16,
    version: *const c_char,
    device_type: *const c_char,
    disco: *const Discovery,
    out: *mut *mut DeviceHandle,
    err: *mut *mut c_char,
) -> i32 {
    guard(err, || {
        let id = unsafe { req_str(id, "device id") }?;
        let key = unsafe { req_str(local_key, "local key") }?;
        let version = unsafe { opt_str(version, "version") }?.unwrap_or("auto");
        let version = Version::parse(version)
            .ok_or_else(|| bad_arg(format!("unknown protocol version '{version}'")))?;
        let dev_type = unsafe { opt_str(device_type, "device type") }?.unwrap_or("auto");
        let dev_type = DeviceType::parse(dev_type)
            .ok_or_else(|| bad_arg(format!("unknown device type '{dev_type}'")))?;

        let mut builder = Device::builder(id, key.as_bytes())
            .port(port)
            .version(version)
            .dev_type(dev_type)
            // Shorter than the 5 s that callers wait by default, so that they get
            // the reason for a failure instead of a bare timeout.
            .connect_timeout(Duration::from_secs(3))
            .handshake_timeout(Some(Duration::from_secs(3)));
        if let Some(address) = unsafe { opt_str(address, "address") }? {
            builder = builder.address(address);
        }
        if let Some(disco) = unsafe { disco.as_ref() } {
            builder = builder.rediscover(disco);
        }

        let _rt = runtime()?.enter();
        let device = builder.connect()?;
        let events = Mutex::new(Events {
            listener: device.listener(),
            state: device.watch_connection_state(),
        });
        let handle = DeviceHandle {
            device,
            device22: dev_type == DeviceType::Device22 || version == Version::V3_2,
            events,
        };
        unsafe { *out = Box::into_raw(Box::new(handle)) };
        Ok(())
    })
}

/// Replaces a bare timeout with the likely reason. A v3.2-v3.4 device ignores
/// requests it cannot decrypt, so a wrong key shows up as silence, not an error.
fn explain(device: &Device, e: TuyaError) -> Failure {
    if !matches!(e, TuyaError::Timeout) {
        return e.into();
    }
    const HINT: &str = "the local key or protocol version may be wrong";
    let failure = *device.watch_failure().borrow();
    let message = match failure {
        _ if device.is_connected() => format!("connected, but the device did not answer; {HINT}"),
        Some(why @ (LinkFailure::HandshakeTimeout | LinkFailure::Closed)) => {
            format!("device is not connected: {why}; {HINT}")
        }
        Some(why) => format!("device is not connected: {why}"),
        None => "device did not connect in time".into(),
    };
    Failure(ERR_TIMEOUT, message)
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_device_wait_connected(
    dev: *const DeviceHandle,
    timeout_ms: u32,
    err: *mut *mut c_char,
) -> i32 {
    guard(err, || {
        let device = &unsafe { handle(dev) }?.device;
        runtime()?
            .block_on(device.wait_connected(millis(timeout_ms)))
            .map_err(|e| explain(device, e))
    })
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_device_is_connected(dev: *const DeviceHandle) -> i32 {
    unsafe { dev.as_ref() }.is_some_and(|d| d.device.is_connected()) as i32
}

/// The `dps` object of a frame: top level in query replies, under `data` in
/// v3.4/v3.5 pushes.
fn dps_of(msg: &Message) -> Option<Value> {
    let json: Value = serde_json::from_slice(&msg.payload).ok()?;
    let dps = json.get("dps").or_else(|| json.get("data")?.get("dps"))?;
    dps.is_object().then(|| dps.clone())
}

/// Queries the device and returns its data points as a JSON object.
///
/// The protocol does not tie a reply to its request, so this goes by command
/// code: a query reply carries the query's code, while a push (which may hold
/// only the points that changed) carries `Status`. device22 devices answer their
/// special query with pushes, so for them any frame with data points counts.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_device_get_status(
    dev: *const DeviceHandle,
    timeout_ms: u32,
    out: *mut *mut c_char,
    err: *mut *mut c_char,
) -> i32 {
    guard(err, || {
        let h = unsafe { handle(dev) }?;
        let device = &h.device;
        let mut other_reply = None;
        let work = async {
            device.wait_connected(millis(timeout_ms)).await?;
            let mut listener = device.listener();
            let mut auth_error = device.watch_error();
            device.query().await?;
            loop {
                let event = tokio::select! {
                    event = listener.recv() => event,
                    Ok(_) = auth_error.wait_for(Option::is_some) => {
                        let e = device.watch_error().borrow().clone();
                        match e {
                            Some(e) => return Err(TuyaError::Core(e)),
                            None => continue,
                        }
                    }
                };
                match event {
                    Some(Event::Frame(msg)) => {
                        let is_reply = msg.cmd == CommandType::DpQuery.code()
                            || msg.cmd == CommandType::DpQueryNew.code();
                        match dps_of(&msg) {
                            Some(dps) if is_reply || h.device22 => return Ok(dps),
                            None if is_reply && !msg.payload.is_empty() => {
                                other_reply =
                                    Some(String::from_utf8_lossy(&msg.payload).into_owned());
                            }
                            _ => {}
                        }
                    }
                    Some(Event::Lagged(_)) => {}
                    None => return Err(TuyaError::Closed),
                }
            }
        };
        let result = runtime()?.block_on(async {
            tokio::time::timeout(millis(timeout_ms), work)
                .await
                .unwrap_or(Err(TuyaError::Timeout))
        });
        match (result, other_reply) {
            (Ok(dps), _) => {
                unsafe { *out = to_c(&dps.to_string()) };
                Ok(())
            }
            (Err(TuyaError::Timeout), Some(text)) => Err(Failure(
                ERR_PROTOCOL,
                format!("device answered the status query without data points: {text}"),
            )),
            (Err(e), _) => Err(explain(device, e)),
        }
    })
}

/// Sends data points, given as a JSON object such as `{"1":true}`. Waits for the
/// connection if needed (up to 5 s), but not for the device to confirm.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_device_set_dps(
    dev: *const DeviceHandle,
    dps_json: *const c_char,
    err: *mut *mut c_char,
) -> i32 {
    guard(err, || {
        let device = &unsafe { handle(dev) }?.device;
        let dps: Value = serde_json::from_str(unsafe { req_str(dps_json, "dps") }?)
            .map_err(|e| bad_arg(format!("dps is not valid JSON: {e}")))?;
        if !dps.is_object() {
            return Err(bad_arg("dps must be a JSON object such as {\"1\":true}"));
        }
        runtime()?
            .block_on(device.set_dps(dps))
            .map_err(|e| explain(device, e))
    })
}

/// Waits for the next event. `kind` is `EVENT_NONE` if none came in time. `text`
/// is the JSON payload of a message, the reason for a disconnect, or the number
/// of messages lost; otherwise null. Returns `ERR_CLOSED` once the device closes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_device_next_event(
    dev: *const DeviceHandle,
    timeout_ms: u32,
    kind: *mut i32,
    text: *mut *mut c_char,
    err: *mut *mut c_char,
) -> i32 {
    guard(err, || {
        let h = unsafe { handle(dev) }?;
        let mut events = h.events.lock().unwrap_or_else(PoisonError::into_inner);
        let Events { listener, state } = &mut *events;
        let next = async {
            loop {
                tokio::select! {
                    biased;
                    changed = state.changed() => {
                        if changed.is_err() {
                            return Err(TuyaError::Closed);
                        }
                        match *state.borrow_and_update() {
                            ConnectionState::Pending => {}
                            ConnectionState::Connected => return Ok((EVENT_CONNECTED, None)),
                            ConnectionState::Disconnected => {
                                let auth = h.device.watch_error().borrow().clone();
                                let link = *h.device.watch_failure().borrow();
                                let why = auth
                                    .map(|e| TuyaError::Core(e).to_string())
                                    .or_else(|| link.map(|f| f.to_string()));
                                return Ok((EVENT_DISCONNECTED, why));
                            }
                        }
                    }
                    event = listener.recv() => match event {
                        Some(Event::Frame(msg)) if msg.payload.is_empty() => {} // bare ack
                        Some(Event::Frame(msg)) => {
                            let payload = String::from_utf8_lossy(&msg.payload).into_owned();
                            return Ok((EVENT_MESSAGE, Some(payload)));
                        }
                        Some(Event::Lagged(n)) => return Ok((EVENT_LAGGED, Some(n.to_string()))),
                        None => return Err(TuyaError::Closed),
                    }
                }
            }
        };
        let (k, t) = runtime()?.block_on(async {
            tokio::time::timeout(millis(timeout_ms), next)
                .await
                .unwrap_or(Ok((EVENT_NONE, None)))
        })?;
        unsafe {
            *kind = k;
            *text = t.map_or(std::ptr::null_mut(), |t| to_c(&t));
        }
        Ok(())
    })
}

/// Disconnects. Calls that are waiting on the device return `ERR_CLOSED`. The
/// handle still has to be freed.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_device_close(dev: *const DeviceHandle) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        if let (Some(h), Ok(rt)) = (unsafe { dev.as_ref() }, runtime()) {
            rt.block_on(h.device.close());
        }
    }));
}

#[unsafe(no_mangle)]
pub unsafe extern "C" fn rustuya_device_free(dev: *mut DeviceHandle) {
    if !dev.is_null() {
        unsafe { rustuya_device_close(dev) };
        let _ = catch_unwind(AssertUnwindSafe(|| drop(unsafe { Box::from_raw(dev) })));
    }
}
