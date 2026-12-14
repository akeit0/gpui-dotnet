// Generated from bindings/application.json.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u16)]
pub(crate) enum AppCommand {
    Open = 1,
    Close = 2,
    Activate = 3,
    SetTitle = 4,
    Resize = 5,
    Minimize = 6,
    ToggleMaximize = 7,
    SetTheme = 8,
    RefreshCode = 9,
    SetImageBudget = 10,
    EvictImage = 11,
    ToggleFullscreen = 12,
    ShowToast = 13,
    DismissToast = 14,
    ClearToasts = 15,
    SetTray = 20,
    RemoveTray = 21,
}

impl AppCommand {
    pub(crate) fn decode(id: u16, window: u64, flags: u16, version: u16, length: i32) -> Result<Self, i32> {
        let (kind, scoped, mask, expected, range) = match id {
            1 => (Self::Open, true, 511u16, 1, 25..=4120),
            2 => (Self::Close, true, 0u16, 0, 0..=0),
            3 => (Self::Activate, true, 0u16, 0, 0..=0),
            4 => (Self::SetTitle, true, 0u16, 1, 1..=4096),
            5 => (Self::Resize, true, 0u16, 1, 8..=8),
            6 => (Self::Minimize, true, 0u16, 0, 0..=0),
            7 => (Self::ToggleMaximize, true, 0u16, 0, 0..=0),
            8 => (Self::SetTheme, false, 0u16, 1, 80..=80),
            9 => (Self::RefreshCode, false, 0u16, 0, 0..=0),
            10 => (Self::SetImageBudget, false, 0u16, 1, 24..=24),
            11 => (Self::EvictImage, false, 0u16, 1, 1..=1048576),
            12 => (Self::ToggleFullscreen, true, 0u16, 0, 0..=0),
            13 => (Self::ShowToast, true, 0u16, 1, 26..=20760),
            14 => (Self::DismissToast, true, 0u16, 1, 1..=256),
            15 => (Self::ClearToasts, true, 0u16, 0, 0..=0),
            20 => (Self::SetTray, false, 0u16, 1, 38..=1048576),
            21 => (Self::RemoveTray, false, 0u16, 0, 0..=0),
            _ => return Err(-62),
        };
        if scoped && window == 0 { return Err(-61); }
        if (!scoped && window != 0) || flags & !mask != 0 || version != expected || !range.contains(&length) { return Err(-62); }
        Ok(kind)
    }
}
