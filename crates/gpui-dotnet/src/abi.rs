use std::mem::size_of;

pub const ABI_VERSION: u32 = 13;

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NativeArtifactKey {
    pub source: u64,
    pub artifact: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct NodeRecord {
    pub component: u16,
    pub flags: u16,
    pub data_offset: u32,
    pub data_length: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct OpRecord {
    pub node: u32,
    pub code: u16,
    pub value_kind: u16,
    pub a: u64,
    pub b: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct ChildRecord {
    pub parent: u32,
    pub child: u32,
}

#[repr(C)]
pub struct RenderArena {
    pub nodes: *mut NodeRecord,
    pub node_length: i32,
    pub node_capacity: i32,
    pub ops: *mut OpRecord,
    pub op_length: i32,
    pub op_capacity: i32,
    pub children: *mut ChildRecord,
    pub child_length: i32,
    pub child_capacity: i32,
    pub utf8: *mut u8,
    pub utf8_length: i32,
    pub utf8_capacity: i32,
    pub generation: u32,
    // ABI 4: flags and the legacy growth-request fields are reserved and must be zero.
    pub flags: u32,
    pub required_node_capacity: i32,
    pub required_op_capacity: i32,
    pub required_child_capacity: i32,
    pub required_utf8_capacity: i32,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct NativeClickEvent {
    pub x: f32,
    pub y: f32,
    pub buttons: u32,
    pub modifiers: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct NativeResourceCommand {
    pub owner_view: u32,
    pub resource_kind: u16,
    pub command: u16,
    pub key: *const u8,
    pub key_length: i32,
    pub data: *const u8,
    pub data_length: i32,
    pub reserved: u32,
    pub a: u64,
    pub b: u64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct NativeExtensionCommand {
    pub owner_view: u32,
    pub command: u16,
    pub flags: u16,
    pub schema_version: u32,
    pub reserved: u32,
    pub schema_hash: u64,
    pub expected_revision: u64,
    pub extension_id: *const u8,
    pub extension_id_length: i32,
    pub component_kind: *const u8,
    pub component_kind_length: i32,
    pub key: *const u8,
    pub key_length: i32,
    pub payload: *const u8,
    pub payload_length: i32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct NativeControlEvent {
    pub kind: u16,
    pub flags: u16,
    pub reserved: u32,
    pub revision: u64,
    pub data: *const u8,
    pub data_length: i32,
    pub reserved2: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct NativeApplicationCommand {
    pub window_id: u64,
    pub generation: u64,
    pub payload: *const u8,
    pub payload_length: i32,
    pub command: u16,
    pub flags: u16,
    pub payload_version: u16,
    pub reserved: u16,
}

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct NativeThemePayload {
    pub version: u32,
    pub appearance: u32,
    pub background: u32,
    pub text: u32,
    pub text_muted: u32,
    pub text_placeholder: u32,
    pub text_on_accent: u32,
    pub border: u32,
    pub border_variant: u32,
    pub border_focused: u32,
    pub surface_background: u32,
    pub element_background: u32,
    pub element_hover: u32,
    pub element_active: u32,
    pub accent: u32,
    pub info: u32,
    pub info_background: u32,
    pub error: u32,
    pub scrollbar_thumb_background: u32,
    pub scrollbar_track_background: u32,
}

/// Application-scoped image-cache spill budget, carried in the application command's byte
/// pointer like the theme payload. `max_bytes == 0` disables the spill tier (pure live-set);
/// `max_entries == 0` leaves the entry count uncapped (bytes rule alone).
#[repr(C)]
#[derive(Clone, Copy)]
pub struct NativeImageCacheBudget {
    pub version: u32,
    pub reserved: u32,
    pub max_bytes: u64,
    pub max_entries: u64,
}

pub const IMAGE_CACHE_BUDGET_VERSION: u32 = 1;
pub(crate) fn parse_image_cache_budget(bytes: &[u8]) -> Result<(u64, u64), i32> {
    if bytes.len() != 24
        || bytes[..4] != IMAGE_CACHE_BUDGET_VERSION.to_le_bytes()
        || bytes[4..8] != [0; 4]
    {
        return Err(-62);
    }
    Ok((
        u64::from_le_bytes(bytes[8..16].try_into().unwrap()),
        u64::from_le_bytes(bytes[16..].try_into().unwrap()),
    ))
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct NativeMenuCommand {
    pub items: *const NativeMenuRecord,
    pub item_length: i32,
    pub reserved: u32,
    pub reserved2: u32,
    pub generation: u64,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct NativeMenuRecord {
    pub parent: u32,
    pub kind: u16,
    pub flags: u16,
    pub action_id: u64,
    pub title: *const u8,
    pub title_length: i32,
    pub reserved: u32,
}

pub type ManagedRenderFn = unsafe extern "C" fn(u64, *mut RenderArena, *mut u32, *mut u64) -> i32;
pub type ManagedRenderCompletedFn = unsafe extern "C" fn(u64, u64, i32) -> i32;
pub type ManagedClickFn = unsafe extern "C" fn(u64, u64, u64, *const NativeClickEvent) -> i32;
pub type ManagedListRenderRangeFn =
    unsafe extern "C" fn(u64, u64, u64, u32, u32, *mut RenderArena, *mut u32, *mut u64) -> i32;
pub type ManagedReleaseArtifactFn = unsafe extern "C" fn(u64, u64, u64, i32) -> i32;
pub type ManagedAcceptArtifactFn = unsafe extern "C" fn(u64, u64, u64) -> i32;
pub type ManagedDynamicFrameFn = unsafe extern "C" fn(u64, u32) -> i32;
pub type ManagedControlEventFn = unsafe extern "C" fn(u64, u64, *const NativeControlEvent) -> i32;
pub type ManagedApplicationStartedFn = unsafe extern "C" fn(u64) -> i32;
pub type ManagedApplicationReadyFn = unsafe extern "C" fn(u64) -> i32;
pub type ManagedWindowClosedFn = unsafe extern "C" fn(u64, u64, i32) -> i32;
pub type ManagedWindowOpenedFn = unsafe extern "C" fn(u64, u64) -> i32;
pub type ManagedWindowPlacementFn =
    unsafe extern "C" fn(u64, u64, *const NativeWindowPlacement) -> i32;
pub type ManagedMenuActionFn = unsafe extern "C" fn(u64, u64) -> i32;
pub type ManagedMenuAppliedFn = unsafe extern "C" fn(u64, u16, u64) -> i32;

#[repr(C)]
#[derive(Clone, Copy)]
pub struct ManagedCallbacks {
    pub struct_size: u32,
    pub render: Option<ManagedRenderFn>,
    pub click: Option<ManagedClickFn>,
    pub list_render_range: Option<ManagedListRenderRangeFn>,
    pub control_event: Option<ManagedControlEventFn>,
    pub application_started: Option<ManagedApplicationStartedFn>,
    pub window_closed: Option<ManagedWindowClosedFn>,
    pub menu_action: Option<ManagedMenuActionFn>,
    pub dynamic_frame: Option<ManagedDynamicFrameFn>,
    pub render_completed: Option<ManagedRenderCompletedFn>,
    pub release_artifact: Option<ManagedReleaseArtifactFn>,
    pub accept_artifact: Option<ManagedAcceptArtifactFn>,
    pub menu_applied: Option<ManagedMenuAppliedFn>,
    pub window_placement: Option<ManagedWindowPlacementFn>,
    pub window_opened: Option<ManagedWindowOpenedFn>,
    pub application_ready: Option<ManagedApplicationReadyFn>,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeWindowPlacement {
    pub left: f32,
    pub top: f32,
    pub width: f32,
    pub height: f32,
    pub state: u32,
    pub reserved: u32,
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn acceptance_callback_extends_the_callback_table() {
        let pointer_size = std::mem::size_of::<usize>();
        assert_eq!(std::mem::size_of::<ManagedCallbacks>(), 16 * pointer_size);
        assert_eq!(
            std::mem::offset_of!(ManagedCallbacks, application_ready),
            15 * pointer_size
        );
        assert_eq!(
            std::mem::offset_of!(ManagedCallbacks, window_opened),
            14 * pointer_size
        );
        assert_eq!(
            std::mem::offset_of!(ManagedCallbacks, window_placement),
            13 * pointer_size
        );
        assert_eq!(std::mem::size_of::<NativeWindowPlacement>(), 24);
        assert_eq!(std::mem::offset_of!(NativeWindowPlacement, state), 16);
        assert_eq!(
            std::mem::offset_of!(ManagedCallbacks, menu_applied),
            12 * pointer_size
        );
        assert_eq!(std::mem::size_of::<NativeMenuCommand>(), 32);
        assert_eq!(std::mem::offset_of!(NativeMenuCommand, generation), 24);
        assert_eq!(
            std::mem::offset_of!(ManagedCallbacks, render_completed),
            9 * pointer_size
        );
        assert_eq!(
            std::mem::offset_of!(ManagedCallbacks, release_artifact),
            10 * pointer_size
        );
        assert_eq!(
            std::mem::offset_of!(ManagedCallbacks, accept_artifact),
            11 * pointer_size
        );
        assert_eq!(std::mem::size_of::<NativeArtifactKey>(), 16);
        assert_eq!(std::mem::offset_of!(NativeArtifactKey, artifact), 8);
        assert_eq!(
            std::mem::offset_of!(NativeApi, invalidate_artifacts),
            16 + 8 * pointer_size
        );
        assert_eq!(ABI_VERSION, 13);
    }

    #[test]
    fn image_cache_budget_layout_matches_managed_contract() {
        assert_eq!(std::mem::size_of::<NativeImageCacheBudget>(), 24);
        assert_eq!(std::mem::offset_of!(NativeImageCacheBudget, version), 0);
        assert_eq!(std::mem::offset_of!(NativeImageCacheBudget, reserved), 4);
        assert_eq!(std::mem::offset_of!(NativeImageCacheBudget, max_bytes), 8);
        assert_eq!(
            std::mem::offset_of!(NativeImageCacheBudget, max_entries),
            16
        );
        assert_eq!(IMAGE_CACHE_BUDGET_VERSION, 1);
    }

    #[test]
    fn budget_checks_version_reserved_and_size() {
        let mut b = [0; 24];
        b[0] = 1;
        b[8..].fill(255);
        assert_eq!(parse_image_cache_budget(&b), Ok((u64::MAX, u64::MAX)));
        assert!(parse_image_cache_budget(&b[..23]).is_err());
        b[0] = 2;
        assert!(parse_image_cache_budget(&b).is_err());
        b[0] = 1;
        b[4] = 1;
        assert!(parse_image_cache_budget(&b).is_err());
    }

    #[test]
    fn command_layout_matches_managed() {
        assert_eq!(size_of::<NativeApi>(), 104);
        assert_eq!(std::mem::offset_of!(NativeApi, capabilities), 88);
        assert_eq!(std::mem::offset_of!(NativeApi, window_presentation), 96);
        assert_eq!(size_of::<NativeApplicationCommand>(), 40);
        assert_eq!(std::mem::offset_of!(NativeApplicationCommand, payload), 16);
        assert_eq!(std::mem::offset_of!(NativeApplicationCommand, command), 28);
        assert_eq!(
            std::mem::offset_of!(NativeApplicationCommand, payload_version),
            32
        );
    }
}

pub type WindowPresentationFn = unsafe extern "C" fn(u64) -> u32;
pub type ValidateRenderFn = unsafe extern "C" fn(*const RenderArena, u32) -> i32;
pub type RunApplicationFn = unsafe extern "C" fn(u64, *const ManagedCallbacks) -> i32;
pub type NotifyViewFn = unsafe extern "C" fn(u64) -> i32;
pub type InvalidateArtifactsFn = unsafe extern "C" fn(u64, *const NativeArtifactKey, i32) -> i32;
pub type DispatchCommandFn = unsafe extern "C" fn(u64, *const NativeResourceCommand) -> i32;
pub type DispatchExtensionCommandFn =
    unsafe extern "C" fn(u64, *const NativeExtensionCommand) -> i32;
pub type DispatchApplicationCommandFn =
    unsafe extern "C" fn(u64, *const NativeApplicationCommand) -> i32;
pub type DispatchApplicationMenuFn = unsafe extern "C" fn(u64, *const NativeMenuCommand) -> i32;
pub type SupportsExtensionFn = unsafe extern "C" fn(*const u8, i32, u32, u64) -> i32;

#[repr(C)]
pub struct NativeApi {
    pub struct_size: u32,
    pub abi_version: u32,
    pub schema_hash: u64,
    pub validate_render: Option<ValidateRenderFn>,
    pub run_application: Option<RunApplicationFn>,
    pub notify_view: Option<NotifyViewFn>,
    pub dispatch_command: Option<DispatchCommandFn>,
    pub dispatch_application_command: Option<DispatchApplicationCommandFn>,
    pub dispatch_application_menu: Option<DispatchApplicationMenuFn>,
    pub supports_extension: Option<SupportsExtensionFn>,
    pub dispatch_extension_command: Option<DispatchExtensionCommandFn>,
    pub invalidate_artifacts: Option<InvalidateArtifactsFn>,
    pub capabilities: u64,
    pub window_presentation: Option<WindowPresentationFn>,
}

impl NativeApi {
    pub const fn struct_size() -> u32 {
        size_of::<Self>() as u32
    }
}
