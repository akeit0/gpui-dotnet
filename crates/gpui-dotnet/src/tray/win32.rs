use super::TrayDescriptor;
use crate::abi::ManagedCallbacks;
use raw_window_handle::{HasWindowHandle, RawWindowHandle};
use std::{
    cell::{Cell, RefCell},
    collections::HashMap,
    rc::Rc,
};
use windows::{
    Win32::{
        Foundation::*,
        System::LibraryLoader::GetModuleHandleW,
        UI::{Shell::*, WindowsAndMessaging::*},
    },
    core::{PCWSTR, w},
};

const CLASS: PCWSTR = w!("GpuiDotnet.Tray");

struct WindowClass(HINSTANCE);
impl Drop for WindowClass {
    fn drop(&mut self) {
        unsafe {
            let _ = UnregisterClassW(CLASS, Some(self.0));
        }
    }
}
const NOTIFY: u32 = WM_APP + 1;
const RETRY_TIMER: usize = 1;
const RETRY_MS: u32 = 2000;
const MAX_RETRIES: u8 = 5;

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum IconState {
    Waiting(u8),
    Visible,
    Unavailable,
}

impl IconState {
    fn failed(self, schedule: impl FnOnce() -> bool) -> Self {
        let attempts = match self {
            Self::Visible => 0,
            Self::Waiting(count) => count,
            Self::Unavailable => return Self::Unavailable,
        };
        if attempts < MAX_RETRIES && schedule() {
            Self::Waiting(attempts + 1)
        } else {
            Self::Unavailable
        }
    }
}

// All shell operations run on the GPUI thread. Never borrow these across a
// Windows call (especially the nested message loop in TrackPopupMenu).
thread_local! {
    static ACTIVE: RefCell<Option<Rc<Tray>>> = const { RefCell::new(None) };
    static HIDDEN: RefCell<HashMap<u64, HWND>> = RefCell::new(HashMap::new());
}

struct Tray {
    _class: Rc<WindowClass>,
    data: NOTIFYICONDATAW,
    owns_icon: bool,
    icon: Cell<IconState>,
    taskbar_created: u32,
    application_id: u64,
    callbacks: ManagedCallbacks,
    descriptor: TrayDescriptor,
}

impl Drop for Tray {
    fn drop(&mut self) {
        unsafe {
            let _ = Shell_NotifyIconW(NIM_DELETE, &self.data);
            let _ = DestroyWindow(self.data.hWnd);
            if self.owns_icon {
                let _ = DestroyIcon(self.data.hIcon);
            }
        }
    }
}

pub(crate) fn installed() -> bool {
    ACTIVE.with_borrow(|active| {
        active
            .as_ref()
            .is_some_and(|tray| tray.icon.get() != IconState::Unavailable)
    })
}

fn icon_visible() -> bool {
    ACTIVE.with_borrow(|active| {
        active
            .as_ref()
            .is_some_and(|tray| tray.icon.get() == IconState::Visible)
    })
}

impl Tray {
    /// Adds the icon, or schedules another attempt while the shell is unavailable.
    fn add(&self) {
        unsafe {
            let state = if Shell_NotifyIconW(NIM_ADD, &self.data).as_bool() {
                IconState::Visible
            } else {
                self.icon
                    .get()
                    .failed(|| SetTimer(Some(self.data.hWnd), RETRY_TIMER, RETRY_MS, None) != 0)
            };
            self.icon.set(state);
            if !matches!(state, IconState::Waiting(_)) {
                let _ = KillTimer(Some(self.data.hWnd), RETRY_TIMER);
            }
            if state == IconState::Unavailable {
                // Keep the owner for TaskbarCreated, but never strand windows behind a missing icon.
                restore_all();
            }
        }
    }
}

fn hwnd(window: &gpui::Window) -> Option<HWND> {
    match HasWindowHandle::window_handle(window).ok()?.as_raw() {
        RawWindowHandle::Win32(handle) => Some(HWND(handle.hwnd.get() as _)),
        _ => None,
    }
}

pub(crate) fn remember_hidden(id: u64, window: &gpui::Window) {
    if let Some(handle) = hwnd(window) {
        HIDDEN.with_borrow_mut(|hidden| hidden.insert(id, handle));
    }
}

pub(crate) fn try_hide(id: u64, window: &gpui::Window) -> bool {
    let Some(handle) = hwnd(window) else {
        return false;
    };
    // A user close must not hide a window while no icon can bring it back.
    if !icon_visible() || !unsafe { ShowWindowAsync(handle, SW_HIDE).as_bool() } {
        return false;
    }
    HIDDEN.with_borrow_mut(|hidden| hidden.insert(id, handle));
    crate::app_host::tray_hidden(id, true);
    true
}

pub(crate) fn forget(id: u64) {
    HIDDEN.with_borrow_mut(|hidden| hidden.remove(&id));
}

// A hidden GPUI window may only record zoom as an initial placement. Send the
// final show mode directly and keep the restore path until Win32 accepts it.
fn show_hidden(id: u64, show: impl FnOnce(HWND) -> bool) -> bool {
    let Some(handle) = HIDDEN.with_borrow(|hidden| hidden.get(&id).copied()) else {
        return false;
    };
    if show(handle) {
        forget(id);
        crate::app_host::tray_hidden(id, false);
    }
    true
}

fn show_window(handle: HWND) -> bool {
    unsafe {
        if ShowWindowAsync(handle, SW_SHOW).as_bool() {
            return true;
        }
        // The owner thread can still show the window if posting failed.
        // ShowWindow returns previous visibility, so check the resulting state.
        let _ = ShowWindow(handle, SW_SHOW);
        IsWindowVisible(handle).as_bool()
    }
}

pub(crate) fn restore(id: u64) {
    show_hidden(id, show_window);
}

pub(crate) fn minimize_hidden(id: u64) -> bool {
    show_hidden(id, |handle| unsafe {
        ShowWindowAsync(handle, SW_MINIMIZE).as_bool()
    })
}

pub(crate) fn toggle_hidden_maximize(id: u64) -> bool {
    show_hidden(id, |handle| unsafe {
        let mode = if IsZoomed(handle).as_bool() {
            SW_RESTORE
        } else {
            SW_MAXIMIZE
        };
        ShowWindowAsync(handle, mode).as_bool()
    })
}

pub(crate) fn remove() {
    drop(ACTIVE.take());
    restore_all();
}

fn restore_all() {
    restore_all_with(show_window);
}

fn restore_all_with(mut show: impl FnMut(HWND) -> bool) {
    // Snapshot only IDs. A Windows call can reenter and close another window.
    let ids = HIDDEN.with_borrow(|hidden| hidden.keys().copied().collect::<Vec<_>>());
    for id in ids {
        show_hidden(id, &mut show);
    }
}

pub(crate) fn install(
    application_id: u64,
    descriptor: TrayDescriptor,
    callbacks: ManagedCallbacks,
) -> i32 {
    match create(application_id, descriptor, callbacks) {
        Ok(tray) => {
            drop(ACTIVE.replace(Some(Rc::new(tray))));
            0
        }
        Err(error) => {
            // The managed action set has changed. A stale icon cannot restore a window.
            remove();
            error.code().0
        }
    }
}

fn create(
    application_id: u64,
    descriptor: TrayDescriptor,
    callbacks: ManagedCallbacks,
) -> windows::core::Result<Tray> {
    unsafe {
        let instance = HINSTANCE(GetModuleHandleW(None)?.0);
        // Replacements share the registration until the last menu owner is destroyed.
        let existing = ACTIVE.with_borrow(|active| active.as_ref().map(|t| t._class.clone()));
        let class = if let Some(class) = existing {
            class
        } else {
            let registration = WNDCLASSW {
                hInstance: instance,
                lpszClassName: CLASS,
                lpfnWndProc: Some(wnd_proc),
                ..Default::default()
            };
            if RegisterClassW(&registration) == 0 {
                return Err(windows::core::Error::from_win32());
            }
            Rc::new(WindowClass(instance))
        };
        let fallback = LoadIconW(None, IDI_APPLICATION)?;
        // The menu owner must be eligible for foreground activation.
        let owner = CreateWindowExW(
            WS_EX_TOOLWINDOW,
            CLASS,
            w!(""),
            WS_POPUP | WS_VISIBLE,
            -32000,
            -32000,
            1,
            1,
            None,
            None,
            Some(instance),
            None,
        )?;
        let path: Vec<u16> = descriptor.icon_path.encode_utf16().chain([0]).collect();
        let icon = if descriptor.icon_path.is_empty() {
            None
        } else {
            LoadImageW(
                None,
                PCWSTR(path.as_ptr()),
                IMAGE_ICON,
                0,
                0,
                LR_LOADFROMFILE | LR_DEFAULTSIZE,
            )
            .ok()
        };
        let mut data = NOTIFYICONDATAW {
            cbSize: size_of::<NOTIFYICONDATAW>() as u32,
            hWnd: owner,
            uID: 1,
            uFlags: NIF_ICON | NIF_MESSAGE | NIF_TIP,
            uCallbackMessage: NOTIFY,
            hIcon: icon.map_or(fallback, |i| HICON(i.0)),
            ..Default::default()
        };
        for (dst, src) in data.szTip.iter_mut().zip(descriptor.tooltip.encode_utf16()) {
            *dst = src;
        }
        let tray = Tray {
            _class: class,
            data,
            owns_icon: icon.is_some(),
            icon: Cell::new(IconState::Waiting(0)),
            taskbar_created: RegisterWindowMessageW(w!("TaskbarCreated")),
            application_id,
            callbacks,
            descriptor,
        };
        // A shell that is not ready yet is not a tray failure. Keep the owner so
        // TaskbarCreated or the retry timer can add the icon later.
        tray.add();
        Ok(tray)
    }
}

unsafe extern "system" fn wnd_proc(owner: HWND, message: u32, wp: WPARAM, lp: LPARAM) -> LRESULT {
    std::panic::catch_unwind(|| {
        let tray = ACTIVE.with_borrow(Clone::clone);
        if let Some(tray) = tray.filter(|t| t.data.hWnd == owner) {
            if message == WM_CLOSE {
                remove();
                return LRESULT(0);
            }
            if (message != 0 && message == tray.taskbar_created)
                || (message == WM_TIMER && wp.0 == RETRY_TIMER)
            {
                if message == WM_TIMER && !matches!(tray.icon.get(), IconState::Waiting(_)) {
                    unsafe {
                        let _ = KillTimer(Some(owner), RETRY_TIMER);
                    }
                } else {
                    tray.add();
                }
                return LRESULT(0);
            }
            if message == NOTIFY && wp.0 == 1 {
                let index = match lp.0 as u32 {
                    WM_LBUTTONUP => Some(0),
                    WM_RBUTTONUP => popup(&tray),
                    _ => None,
                };
                if let Some(item) = index.and_then(|i| tray.descriptor.items.get(i))
                    && ACTIVE.with_borrow(|current| {
                        current.as_ref().is_some_and(|t| Rc::ptr_eq(t, &tray))
                    })
                    && let Some(callback) = tray.callbacks.menu_action
                {
                    if unsafe { callback(tray.application_id, item.action_id) } != 0 {
                        // A failed managed callback cannot be the only route back to the app.
                        remove();
                    }
                }
                return LRESULT(0);
            }
        }
        unsafe { DefWindowProcW(owner, message, wp, lp) }
    })
    .unwrap_or(LRESULT(0))
}

struct Popup(HMENU);
impl Drop for Popup {
    fn drop(&mut self) {
        unsafe {
            let _ = DestroyMenu(self.0);
        }
    }
}

fn popup(tray: &Tray) -> Option<usize> {
    unsafe {
        let menu = Popup(CreatePopupMenu().ok()?);
        for (index, item) in tray.descriptor.items.iter().enumerate() {
            let label: Vec<u16> = item
                .label
                .replace('&', "&&")
                .encode_utf16()
                .chain([0])
                .collect();
            AppendMenuW(menu.0, MF_STRING, index + 1, PCWSTR(label.as_ptr())).ok()?;
        }
        let mut point = POINT::default();
        GetCursorPos(&mut point).ok()?;
        let owner = tray.data.hWnd;
        let _ = SetForegroundWindow(owner);
        let choice = TrackPopupMenu(
            menu.0,
            TPM_RETURNCMD | TPM_RIGHTBUTTON,
            point.x,
            point.y,
            None,
            owner,
            None,
        )
        .0;
        let _ = PostMessageW(Some(owner), WM_NULL, WPARAM(0), LPARAM(0));
        (choice as usize).checked_sub(1)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn failed_show_preserves_tray_restore_path() {
        let id = u64::MAX - 77;
        HIDDEN.with_borrow_mut(|hidden| hidden.insert(id, HWND::default()));
        assert!(show_hidden(id, |_| false));
        assert!(show_hidden(id, |_| true));
        assert!(!show_hidden(id, |_| panic!("already shown")));
    }

    #[test]
    fn bulk_restore_keeps_only_failed_windows_tracked() {
        let first = u64::MAX - 78;
        let second = first - 1;
        HIDDEN.with_borrow_mut(|hidden| {
            hidden.insert(first, HWND::default());
            hidden.insert(second, HWND::default());
        });
        let mut attempts = 0;
        restore_all_with(|_| {
            attempts += 1;
            attempts == 1
        });
        assert_eq!(attempts, 2);
        assert_eq!(HIDDEN.with_borrow(HashMap::len), 1);
        restore_all_with(|_| true);
        assert!(HIDDEN.with_borrow(HashMap::is_empty));
    }

    #[test]
    fn missing_shell_has_bounded_retries_and_timer_failure_falls_back_immediately() {
        let mut state = IconState::Visible;
        for count in 1..=MAX_RETRIES {
            state = state.failed(|| true);
            assert_eq!(state, IconState::Waiting(count));
        }
        assert_eq!(
            state.failed(|| panic!("retry limit reached")),
            IconState::Unavailable
        );
        assert_eq!(
            IconState::Waiting(0).failed(|| false),
            IconState::Unavailable
        );
    }
}
