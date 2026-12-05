//! Windows 系统托盘(通知区图标)支持。
//!
//! 应用级命令 INSTALL_COMMAND/REMOVE_COMMAND 在 GPUI 事件循环线程上创建一个隐藏的
//! Win32 消息窗口并注册 Shell_NotifyIconW 图标;托盘菜单点击/图标左键双击通过既有
//! 的 `menu_action` 托管回调携带 action_id 回到托管层(与 GpuiMenu 同一注册表)。
//!
//! 消息窗口创建在 GPUI 事件循环线程上,该线程的 Win32 消息泵会派发本窗口的消息,
//! 因此托盘回调天然运行在应用线程上,与其它事件回调的线程约定一致。

use std::collections::HashMap;
use std::sync::Mutex;
use std::sync::OnceLock;

use crate::abi::ManagedCallbacks;

pub(crate) const INSTALL_COMMAND: u16 = 20;
pub(crate) const REMOVE_COMMAND: u16 = 21;
const PAYLOAD_VERSION: u32 = 1;

/// 托盘载荷头(紧跟在 command.title 指向的缓冲区开头):
/// version, item_count, tooltip_len, icon_len, reserved0, reserved1(各 u32,小端),
/// 之后依次为 tooltip UTF-8、icon 路径 UTF-8,以及 item_count 组
/// { action_id: u64, label_len: u32, label: UTF-8 }。
#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub(crate) struct NativeTrayPayload {
    pub version: u32,
    pub item_count: u32,
    pub tooltip_len: u32,
    pub icon_len: u32,
    pub reserved0: u32,
    pub reserved1: u32,
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct TrayItem {
    pub action_id: u64,
    pub label: String,
}

#[derive(Debug, PartialEq)]
pub(crate) struct TrayDescriptor {
    pub tooltip: String,
    pub icon_path: String,
    pub items: Vec<TrayItem>,
}

fn read_u32_le(bytes: &[u8], offset: usize) -> Option<u32> {
    let slice = bytes.get(offset..offset + 4)?;
    Some(u32::from_le_bytes([slice[0], slice[1], slice[2], slice[3]]))
}

fn read_u64_le(bytes: &[u8], offset: usize) -> Option<u64> {
    let slice = bytes.get(offset..offset + 8)?;
    Some(u64::from_le_bytes([
        slice[0], slice[1], slice[2], slice[3], slice[4], slice[5], slice[6], slice[7],
    ]))
}

fn read_utf8(bytes: &[u8], offset: usize, len: usize) -> Option<String> {
    let slice = bytes.get(offset..offset + len)?;
    let text = std::str::from_utf8(slice).ok()?;
    // 语义字符串禁止 NUL(与框架的字符串校验口径一致)
    if text.contains('\0') {
        return None;
    }
    Some(text.to_owned())
}

/// 从 NativeApplicationCommand 的 title 缓冲区解析托盘描述(校验失败返回负状态码)。
pub(crate) unsafe fn parse_tray(
    command: &crate::abi::NativeApplicationCommand,
) -> Result<TrayDescriptor, i32> {
    unsafe {
        let total = command.title_length as usize;
        if total < std::mem::size_of::<NativeTrayPayload>() {
            return Err(-62);
        }
        let bytes = std::slice::from_raw_parts(command.title, total);
        let header = command.title.cast::<NativeTrayPayload>().read_unaligned();
        if header.version != PAYLOAD_VERSION
            || header.reserved0 != 0
            || header.reserved1 != 0
            || header.item_count == 0
            || header.item_count > 64
        {
            return Err(-62);
        }

        let mut cursor = std::mem::size_of::<NativeTrayPayload>();
        let tooltip = read_utf8(bytes, cursor, header.tooltip_len as usize).ok_or(-63)?;
        cursor += header.tooltip_len as usize;
        let icon_path = read_utf8(bytes, cursor, header.icon_len as usize).ok_or(-63)?;
        cursor += header.icon_len as usize;

        let mut items = Vec::with_capacity(header.item_count as usize);
        for _ in 0..header.item_count {
            let action_id = read_u64_le(bytes, cursor).ok_or(-62)?;
            cursor += 8;
            let label_len = read_u32_le(bytes, cursor).ok_or(-62)? as usize;
            cursor += 4;
            if label_len > bytes.len().saturating_sub(cursor) {
                return Err(-62);
            }
            let label = read_utf8(bytes, cursor, label_len).ok_or(-63)?;
            cursor += label_len;
            if action_id == 0 {
                return Err(-62);
            }
            items.push(TrayItem { action_id, label });
        }
        if cursor != total {
            return Err(-62);
        }
        // NOTIFYICONDATAW szTip 容量 128 个 u16(含终止符)
        if tooltip.is_empty() || tooltip.chars().count() > 127 {
            return Err(-62);
        }

        Ok(TrayDescriptor {
            tooltip,
            icon_path,
            items,
        })
    }
}

// ============================================================
// Win32 互操作
// ============================================================
type Hwnd = isize;
type Hicon = isize;
type Hmenu = isize;
type Lresult = isize;

const WM_APP: u32 = 0x8000;
const TRAY_CALLBACK: u32 = WM_APP + 0x2021;
const NIM_ADD: u32 = 0;
const NIM_DELETE: u32 = 2;
const NIF_MESSAGE: u32 = 1;
const NIF_ICON: u32 = 2;
const NIF_TIP: u32 = 4;
const IMAGE_ICON: u32 = 1;
const LR_LOADFROMFILE: u32 = 0x0010;
const WM_LBUTTONUP: u32 = 0x0202;
const WM_LBUTTONDBLCLK: u32 = 0x0203;
const WM_RBUTTONUP: u32 = 0x0205;
const MF_STRING: u32 = 0;
const MF_SEPARATOR: u32 = 0x0800;
const TPM_RIGHTBUTTON: u32 = 0x0002;
const TPM_RETURNCMD: u32 = 0x0100;
const GWLP_USERDATA: isize = -21;
const IDI_APPLICATION: isize = 32512;
const SW_HIDE: i32 = 0;
const SW_SHOW: i32 = 5;

#[repr(C)]
struct NotifyIconDataW {
    cb_size: u32,
    hwnd: Hwnd,
    uid: u32,
    uflags: u32,
    callback_message: u32,
    hicon: Hicon,
    tip: [u16; 128],
    state: u32,
    state_mask: u32,
    info: [u16; 256],
    version: u32,
    info_title: [u16; 64],
    info_flags: u32,
    guid_item: [u32; 4],
}

impl NotifyIconDataW {
    fn new(hwnd: Hwnd, uid: u32) -> Self {
        Self {
            cb_size: std::mem::size_of::<Self>() as u32,
            hwnd,
            uid,
            uflags: 0,
            callback_message: 0,
            hicon: 0,
            tip: [0; 128],
            state: 0,
            state_mask: 0,
            info: [0; 256],
            version: 0,
            info_title: [0; 64],
            info_flags: 0,
            guid_item: [0; 4],
        }
    }
}

#[repr(C)]
struct WndClassW {
    style: u32,
    wnd_proc: unsafe extern "system" fn(Hwnd, u32, usize, isize) -> Lresult,
    cls_extra: i32,
    wnd_extra: i32,
    instance: isize,
    icon: Hicon,
    cursor: isize,
    background: isize,
    menu_name: *const u16,
    class_name: *const u16,
}

#[repr(C)]
struct PointL {
    x: i32,
    y: i32,
}

#[link(name = "shell32")]
unsafe extern "system" {
    fn Shell_NotifyIconW(message: u32, data: *mut NotifyIconDataW) -> i32;
}

#[link(name = "user32")]
unsafe extern "system" {
    fn RegisterClassW(class: *const WndClassW) -> u16;
    fn CreateWindowExW(
        ex_style: u32,
        class_name: *const u16,
        window_name: *const u16,
        style: u32,
        x: i32,
        y: i32,
        width: i32,
        height: i32,
        parent: Hwnd,
        menu: Hmenu,
        instance: isize,
        param: *mut core::ffi::c_void,
    ) -> Hwnd;
    fn DestroyWindow(hwnd: Hwnd) -> i32;
    fn DefWindowProcW(hwnd: Hwnd, message: u32, wparam: usize, lparam: isize) -> Lresult;
    fn GetModuleHandleW(name: *const u16) -> isize;
    fn LoadImageW(
        instance: isize,
        name: *const u16,
        kind: u32,
        width: i32,
        height: i32,
        flags: u32,
    ) -> Hicon;
    fn LoadIconW(instance: isize, name: isize) -> Hicon;
    fn DestroyIcon(icon: Hicon) -> i32;
    fn SetForegroundWindow(hwnd: Hwnd) -> i32;
    fn GetCursorPos(point: *mut PointL) -> i32;
    fn CreatePopupMenu() -> Hmenu;
    fn AppendMenuW(menu: Hmenu, flags: u32, id: usize, text: *const u16) -> i32;
    fn TrackPopupMenu(
        menu: Hmenu,
        flags: u32,
        x: i32,
        y: i32,
        reserved: i32,
        hwnd: Hwnd,
        rect: *const core::ffi::c_void,
    ) -> i32;
    fn DestroyMenu(menu: Hmenu) -> i32;
    fn SetWindowLongPtrW(hwnd: Hwnd, index: isize, value: isize) -> isize;
    fn GetWindowLongPtrW(hwnd: Hwnd, index: isize) -> isize;
    fn ShowWindowAsync(hwnd: Hwnd, command: i32) -> i32;
}

fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(std::iter::once(0)).collect()
}

fn null_wide() -> &'static [u16] {
    &[0]
}

/// 托盘模块调试日志:追加到 exe 同目录 tray-native.log(失败静默)。
pub(crate) fn tray_log(message: &str) {
    use std::io::Write;
    let Ok(mut file) = std::fs::OpenOptions::new()
        .create(true)
        .append(true)
        .open("tray-native.log")
    else {
        return;
    };
    let now = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0);
    let _ = writeln!(file, "[{now}] {message}");
}

/// 从 gpui Window 取 Win32 HWND(经 raw-window-handle)。
pub(crate) fn hwnd_of_window(window: &gpui::Window) -> Option<isize> {
    use raw_window_handle::HasWindowHandle;
    match HasWindowHandle::window_handle(window).ok()?.as_raw() {
        raw_window_handle::RawWindowHandle::Win32(handle) => Some(handle.hwnd.get() as isize),
        _ => None,
    }
}

/// 隐藏窗口(托盘常驻:X 拦截后调用)。
pub(crate) fn hide_window(hwnd: isize) {
    unsafe {
        ShowWindowAsync(hwnd, SW_HIDE);
    }
}

/// 显示并前置窗口(托盘"显示主窗口")。
pub(crate) fn show_window(hwnd: isize) {
    unsafe {
        ShowWindowAsync(hwnd, SW_SHOW);
        SetForegroundWindow(hwnd);
    }
}

// ============================================================
// 托盘状态
// ============================================================
#[allow(dead_code)]
struct TrayInner {
    application_id: u64,
    hwnd: Hwnd,
    uid: u32,
    hicon: Hicon,
    icon_loaded_from_file: bool,
    tooltip: [u16; 128],
    items: Vec<TrayItem>,
    callbacks: ManagedCallbacks,
}

static TRAYS: OnceLock<Mutex<HashMap<u64, TrayInner>>> = OnceLock::new();
static WINDOW_CLASS_REGISTERED: Mutex<bool> = Mutex::new(false);

fn trays() -> &'static Mutex<HashMap<u64, TrayInner>> {
    TRAYS.get_or_init(|| Mutex::new(HashMap::new()))
}

const CLASS_NAME: &[u16] = &[
    b'g' as u16,
    b'p' as u16,
    b'u' as u16,
    b'i' as u16,
    b'_' as u16,
    b'd' as u16,
    b'o' as u16,
    b't' as u16,
    b'n' as u16,
    b'e' as u16,
    b't' as u16,
    b'_' as u16,
    b't' as u16,
    b'r' as u16,
    b'a' as u16,
    b'y' as u16,
    0,
];

fn ensure_window_class() -> bool {
    let Ok(mut registered) = WINDOW_CLASS_REGISTERED.lock() else {
        return false;
    };
    if *registered {
        return true;
    }
    unsafe {
        let class = WndClassW {
            style: 0,
            wnd_proc: tray_wnd_proc,
            cls_extra: 0,
            wnd_extra: 0,
            instance: GetModuleHandleW(std::ptr::null()),
            icon: 0,
            cursor: 0,
            background: 0,
            menu_name: std::ptr::null(),
            class_name: CLASS_NAME.as_ptr(),
        };
        if RegisterClassW(&class) == 0 {
            return false;
        }
        *registered = true;
    }
    true
}

unsafe fn load_icon(path: &str) -> Option<(Hicon, bool)> {
    unsafe {
        let wide_path = wide(path);
        let handle = LoadImageW(0, wide_path.as_ptr(), IMAGE_ICON, 0, 0, LR_LOADFROMFILE);
        if handle != 0 {
            return Some((handle, true));
        }
        let fallback = LoadIconW(0, IDI_APPLICATION);
        if fallback != 0 {
            return Some((fallback, false));
        }
        None
    }
}

/// 安装托盘图标。必须在 GPUI 事件循环线程上调用(命令处理满足该条件)。
pub(crate) fn install(
    application_id: u64,
    descriptor: TrayDescriptor,
    callbacks: ManagedCallbacks,
) -> i32 {
    if !ensure_window_class() {
        return -70;
    }
    let Some((hicon, from_file)) = (unsafe { load_icon(&descriptor.icon_path) }) else {
        return -71;
    };

    unsafe {
        // 托盘宿主窗口:1×1 像素、定位在屏幕外、可见状态——隐藏窗口无法成为
        // 前台窗口,会导致 TrackPopupMenu 的菜单点击被当作取消而吞掉。
        let data = Box::new(application_id);
        let data_ptr = Box::into_raw(data);
        const WS_POPUP: u32 = 0x8000_0000;
        const WS_VISIBLE: u32 = 0x1000_0000;
        const GWL_EXSTYLE: i32 = -20;
        const WS_EX_TOOLWINDOW: isize = 0x0000_0080;
        let hwnd = CreateWindowExW(
            0,
            CLASS_NAME.as_ptr(),
            null_wide().as_ptr(),
            WS_POPUP | WS_VISIBLE,
            -32000,
            -32000,
            1,
            1,
            0,
            0,
            GetModuleHandleW(std::ptr::null()),
            std::ptr::null_mut(),
        );
        if hwnd == 0 {
            drop(Box::from_raw(data_ptr));
            if from_file {
                DestroyIcon(hicon);
            }
            return -72;
        }
        SetWindowLongPtrW(hwnd, GWL_EXSTYLE as isize, WS_EX_TOOLWINDOW);
        SetWindowLongPtrW(hwnd, GWLP_USERDATA, data_ptr as isize);

        let uid = application_id as u32;
        let mut nid = NotifyIconDataW::new(hwnd, uid);
        nid.uflags = NIF_MESSAGE | NIF_ICON | NIF_TIP;
        nid.callback_message = TRAY_CALLBACK;
        nid.hicon = hicon;
        // szTip:UTF-16 截断到 127 字符 + 终止符
        let tip: Vec<u16> = descriptor.tooltip.encode_utf16().take(127).collect();
        nid.tip[..tip.len()].copy_from_slice(&tip);

        if Shell_NotifyIconW(NIM_ADD, &mut nid) == 0 {
            DestroyWindow(hwnd);
            drop(Box::from_raw(data_ptr));
            if from_file {
                DestroyIcon(hicon);
            }
            return -73;
        }

        let inner = TrayInner {
            application_id,
            hwnd,
            uid,
            hicon,
            icon_loaded_from_file: from_file,
            tooltip: nid.tip,
            items: descriptor.items,
            callbacks,
        };
        match trays().lock() {
            Ok(mut map) => {
                // 重复安装:销毁旧图标与消息窗口;旧 USERDATA 由 WM_NCDESTROY 路径回收
                if let Some(previous) = map.insert(application_id, inner) {
                    let mut old = NotifyIconDataW::new(previous.hwnd, previous.uid);
                    let _ = Shell_NotifyIconW(NIM_DELETE, &mut old);
                    DestroyWindow(previous.hwnd);
                    if previous.icon_loaded_from_file {
                        DestroyIcon(previous.hicon);
                    }
                }
                0
            }
            Err(_) => -32,
        }
    }
}

/// 移除托盘图标(幂等)。
pub(crate) fn remove(application_id: u64) -> i32 {
    let inner = match trays().lock() {
        Ok(mut map) => map.remove(&application_id),
        Err(_) => return -32,
    };
    let Some(inner) = inner else {
        return 0; // 本就不存在,视为已移除
    };
    unsafe {
        let mut nid = NotifyIconDataW::new(inner.hwnd, inner.uid);
        let _ = Shell_NotifyIconW(NIM_DELETE, &mut nid);
        DestroyWindow(inner.hwnd);
        if inner.icon_loaded_from_file {
            DestroyIcon(inner.hicon);
        }
    }
    0
}

unsafe extern "system" fn tray_wnd_proc(
    hwnd: Hwnd,
    message: u32,
    wparam: usize,
    lparam: isize,
) -> Lresult {
    unsafe {
        // WM_NCDESTROY:回收挂载在 USERDATA 上的 application_id 盒子
        if message == 0x0082 {
            let data = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *mut u64;
            if !data.is_null() {
                SetWindowLongPtrW(hwnd, GWLP_USERDATA, 0);
                drop(Box::from_raw(data));
            }
            return 0;
        }

        if message == TRAY_CALLBACK {
            tray_log(&format!("tray callback event=0x{:X}", lparam as u32));
            return on_tray_callback(hwnd, lparam);
        }

        DefWindowProcW(hwnd, message, wparam, lparam)
    }
}

unsafe fn on_tray_callback(hwnd: Hwnd, event: isize) -> Lresult {
    unsafe {
        let data = GetWindowLongPtrW(hwnd, GWLP_USERDATA) as *const u64;
        if data.is_null() {
            tray_log("callback: userdata null");
            return 0;
        }
        let application_id = *data;
        let snapshot = {
            let Ok(map) = trays().lock() else {
                tray_log("callback: trays lock poisoned");
                return 0;
            };
            let Some(inner) = map.get(&application_id) else {
                tray_log("callback: no tray registered for app");
                return 0;
            };
            (inner.items.clone(), inner.callbacks)
        };

        match event as u32 {
            WM_LBUTTONUP | WM_LBUTTONDBLCLK => {
                tray_log("callback: left click");
                // 左键单击/双击:触发第一项(惯例为"显示主窗口")
                if let Some(item) = snapshot.0.first() {
                    invoke_action(snapshot.1, application_id, item.action_id);
                }
                0
            }
            WM_RBUTTONUP => {
                tray_log("callback: right click, showing menu");
                show_context_menu(hwnd, application_id, &snapshot.0, snapshot.1);
                0
            }
            other => {
                tray_log(&format!("callback: other event 0x{other:X}"));
                0
            }
        }
    }
}

unsafe fn show_context_menu(
    hwnd: Hwnd,
    application_id: u64,
    items: &[TrayItem],
    callbacks: ManagedCallbacks,
) {
    unsafe {
        if items.is_empty() {
            return;
        }
        let menu = CreatePopupMenu();
        if menu == 0 {
            tray_log("menu: CreatePopupMenu failed");
            return;
        }
        for (index, item) in items.iter().enumerate() {
            let label = wide(&item.label);
            let flags = MF_STRING;
            // 菜单项 ID 必须从 1 开始:0 在 TPM_RETURNCMD 下与"用户取消"无法区分
            if AppendMenuW(menu, flags, index + 1, label.as_ptr()) == 0 {
                tray_log("menu: AppendMenuW failed");
                DestroyMenu(menu);
                return;
            }
            let _ = MF_SEPARATOR;
        }

        let mut point = PointL { x: 0, y: 0 };
        let _ = GetCursorPos(&mut point);
        // TrackPopupMenu 前置前台切换,否则点击别处菜单不消失
        let foreground_ok = SetForegroundWindow(hwnd);
        tray_log(&format!("menu: SetForegroundWindow -> {foreground_ok}"));
        // TPM_RETURNCMD:返回值即 AppendMenuW 时传入的菜单项 ID(0 = 用户取消)
        let selected = TrackPopupMenu(
            menu,
            TPM_RIGHTBUTTON | TPM_RETURNCMD,
            point.x,
            point.y,
            0,
            hwnd,
            std::ptr::null(),
        );
        DestroyMenu(menu);
        tray_log(&format!("menu: TrackPopupMenu returned {selected}"));

        if selected > 0 {
            let menu_id = (selected - 1) as u32; // 菜单项 ID 从 1 计数
            if let Some(item) = items.get(menu_id as usize) {
                tray_log(&format!(
                    "menu: item {} -> action_id {:#018x}",
                    menu_id, item.action_id
                ));
                invoke_action(callbacks, application_id, item.action_id);
            }
        }
    }
}

unsafe fn invoke_action(callbacks: ManagedCallbacks, application_id: u64, action_id: u64) {
    unsafe {
        let Some(callback) = callbacks.menu_action else {
            tray_log("invoke: no menu_action callback");
            return;
        };
        tray_log(&format!(
            "invoke: menu_action(application={application_id}, action={action_id:#018x})"
        ));
        let status = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
            callback(application_id, action_id)
        }))
        .unwrap_or(-99);
        tray_log(&format!("invoke: menu_action returned {status}"));
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::abi::NativeApplicationCommand;

    fn encode(tooltip: &str, icon: &str, items: &[(u64, &str)], reserved0: u32) -> Vec<u8> {
        let mut bytes = Vec::new();
        let tooltip_bytes = tooltip.as_bytes();
        let icon_bytes = icon.as_bytes();
        for value in [
            PAYLOAD_VERSION,
            items.len() as u32,
            tooltip_bytes.len() as u32,
            icon_bytes.len() as u32,
            reserved0,
            0u32,
        ] {
            bytes.extend_from_slice(&value.to_le_bytes());
        }
        bytes.extend_from_slice(tooltip_bytes);
        bytes.extend_from_slice(icon_bytes);
        for (action_id, label) in items {
            bytes.extend_from_slice(&action_id.to_le_bytes());
            bytes.extend_from_slice(&(label.len() as u32).to_le_bytes());
            bytes.extend_from_slice(label.as_bytes());
        }
        bytes
    }

    fn command(bytes: &[u8]) -> NativeApplicationCommand {
        NativeApplicationCommand {
            window_id: 0,
            command: INSTALL_COMMAND,
            flags: 0,
            reserved: 0,
            title: bytes.as_ptr(),
            title_length: bytes.len() as i32,
            reserved2: 0,
            left: 0.0,
            top: 0.0,
            width: 0.0,
            height: 0.0,
        }
    }

    #[test]
    fn parses_valid_payload() {
        let bytes = encode(
            "定时关机",
            "C:/app.ico",
            &[(0x7472_0000_0000_0001, "显示主窗口"), (0x7472_0000_0000_0002, "退出")],
            0,
        );
        let descriptor = unsafe { parse_tray(&command(&bytes)) }.unwrap();
        assert_eq!(descriptor.tooltip, "定时关机");
        assert_eq!(descriptor.icon_path, "C:/app.ico");
        assert_eq!(descriptor.items.len(), 2);
        assert_eq!(descriptor.items[0].label, "显示主窗口");
        assert_eq!(descriptor.items[1].action_id, 0x7472_0000_0000_0002);
    }

    #[test]
    fn rejects_bad_version_reserved_or_empty_items() {
        // 版本错误
        let mut bytes = encode("t", "i", &[(1, "a")], 0);
        bytes[0..4].copy_from_slice(&99u32.to_le_bytes());
        assert_eq!(unsafe { parse_tray(&command(&bytes)) }, Err(-62));
        // 保留字段非零
        let bytes = encode("t", "i", &[(1, "a")], 7);
        assert_eq!(unsafe { parse_tray(&command(&bytes)) }, Err(-62));
        // 零个菜单项
        let bytes = encode("t", "i", &[], 0);
        assert_eq!(unsafe { parse_tray(&command(&bytes)) }, Err(-62));
    }

    #[test]
    fn rejects_zero_action_id_and_truncated_items() {
        let bytes = encode("t", "i", &[(0, "a")], 0);
        assert_eq!(unsafe { parse_tray(&command(&bytes)) }, Err(-62));

        let mut bytes = encode("t", "i", &[(1, "abc")], 0);
        bytes.pop(); // 截断标签:声明的 label_len 超出剩余字节
        assert_eq!(unsafe { parse_tray(&command(&bytes)) }, Err(-62));
    }

    #[test]
    fn rejects_nul_in_strings_and_tooltip_over_capacity() {
        // 标签含 NUL(长度一致但内容含 NUL)
        let mut bytes = encode("t", "i", &[(1, "ab")], 0);
        let last = bytes.len() - 1;
        bytes[last] = 0;
        assert_eq!(unsafe { parse_tray(&command(&bytes)) }, Err(-63));

        // tooltip 超过 127 字符容量
        let long_tooltip = "a".repeat(200);
        let bytes = encode(&long_tooltip, "i", &[(1, "a")], 0);
        assert_eq!(unsafe { parse_tray(&command(&bytes)) }, Err(-62));
    }
}