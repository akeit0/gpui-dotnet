# PR 描述(提交到 GitHub 时粘贴到描述框)

标题:**Add Windows system tray, close-to-tray interception, window Show/Hide and fixed-size support**

## Summary

Adds four application-level capabilities for Windows desktop apps (utility/tray-resident apps):

1. **System tray (notification area) icon** — `GpuiApplication.SetTray(GpuiTray)` / `RemoveTray()`
   - Icon (from .ico file, fallback to system default), tooltip, popup menu with labeled items.
   - Menu items and left-click/double-click deliver `action_id`s through the existing
     `menu_action` managed callback (same registry as `GpuiMenu`), so no new reverse callbacks
     were added to the ABI callback table for events.
   - Host window is a 1×1 offscreen `WS_POPUP | WS_VISIBLE` window with `WS_EX_TOOLWINDOW`
     (can become foreground so `TrackPopupMenu(TPM_RETURNCMD)` selections register; does not
     appear in the taskbar or Alt+Tab).
2. **Close-to-tray interception** — `GpuiWindow.CloseToTray = true`
   - Registers `Window.on_window_should_close`; a new `window_close_request` entry in
     `ManagedCallbacks` asks managed code whether to veto the close (returns 1) — the native
     side then hides the window (`ShowWindowAsync(SW_HIDE)`) instead of destroying it.
3. **Window Show/Hide commands** — `GpuiWindow.Show()` (command 22)
   - Resolves the Win32 HWND via `raw-window-handle` and calls
     `ShowWindowAsync(SW_SHOW)` + `SetForegroundWindow`.
4. **Fixed-size windows** — `GpuiWindowOptions.FixedSize = true`
   - `window_open` payload upgraded to **version 2**: the previously always-zero `reserved`
     header field now carries the fixed-size flag; native side passes
     `WindowOptions { is_resizable: false }`.
   - Also adds `GpuiWindowOptions.StartHidden` (open-command flags bit 6): the window is
     hidden immediately after creation (before the message pump resumes, so no flash) for
     tray-resident startup.

## Design notes

- Tray and Show/Hide follow the ownership boundary: C# owns state and callbacks; Rust owns
  the native window/icon resources and event loop integration. Menu clicks reuse the
  existing application-menu action registry (`MenuGenerations`), so re-styling or extending
  tray items requires no schema change (tray is an application service, not a snapshot
  component — classification 5 per CONTRIBUTING).
- `ManagedCallbacks` grows by one trailing entry (16 → 17 pointers); both ABI layout tests
  (Rust `abi.rs`, managed `ApplicationModelTests`) were updated, and `csbindgen` regenerates
  the managed mirror.
- Known caveat documented in `GpuiTray`: re-calling `SetMenuBar` clears older action
  generations, so `SetTray` must be re-invoked after changing application menus.

## Testing

- `cargo test --package gpui-dotnet --lib` → 287 passed (includes new fixed-size parse cases
  and the 17-pointer layout assertion).
- `dotnet test tests/Gpui.Tests` → 588 passed (callback-table layout updated;
  `WindowOpenPayload` v2 + fixed-size flag encoding covered).
- Validated end-to-end with a utility app (timed-shutdown tool): tray icon/menu, X-to-tray,
  restore from tray, fixed-size, and start-hidden all exercised on Windows 10/11 (26300).

## Platform

Windows-only feature paths; all new managed APIs no-op gracefully elsewhere (tray install is
dispatched only on the Windows host; `Show` resolves HWND via raw-window-handle and simply
won't find a Win32 handle on other platforms).

---

# 操作步骤(需要你的 GitHub 账号)

1. 浏览器打开 https://github.com/akeit0/gpui-dotnet → 右上角 **Fork** → Create fork
2. 本地添加你的 fork 为远程并推送(会弹出 GitHub 登录/令牌窗口):
   ```sh
   cd D:\CShareProject\StudyProject\gpuitest
   git remote add fork https://github.com/<你的用户名>/gpui-dotnet.git
   git push -u fork local/tray-window-extensions:tray-window-support
   ```
3. 推送后终端会显示一个 **Create a pull request** 链接;或者打开:
   https://github.com/akeit0/gpui-dotnet/compare/main...<你的用户名>:gpui-dotnet:tray-window-support
4. 标题和描述从上面的 PR 描述框复制粘贴 → **Create pull request**

如果 git push 提示认证失败,两种方式任选:
- 安装 GitHub CLI(`winget install GitHub.cli`)后 `gh auth login`,然后我可以代你完成后续;
- 或在 GitHub 创建 Personal Access Token(Settings → Developer settings → Tokens,勾选 repo 权限),推送时用它当密码。
