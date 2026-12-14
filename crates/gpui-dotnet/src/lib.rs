#[cfg(all(feature = "official", feature = "gpui-fast"))]
compile_error!("Select one engine. Use --no-default-features --features gpui-fast for GPUI Fast.");
#[cfg(not(any(feature = "official", feature = "gpui-fast")))]
compile_error!("Enable either official or gpui-fast.");

pub mod abi;
mod accessibility;
#[cfg(all(test, feature = "allocation-tracking"))]
mod allocation_tracking;
mod app_host;
mod arena;
mod collections;
mod components;
mod context_menu;
mod demand;
mod dock;
mod dock_icons;
mod dock_skin;
mod drawing_cache;
mod drawing_commands;
pub mod extension;
mod images;
mod input;
mod item_menu;
mod item_tooltip;
mod materializer;
#[cfg(test)]
mod native_workloads;
mod overlay;
mod pointer;
mod popover_menu;
mod presence;
mod presentation;
mod resources;
mod scrolling;
#[rustfmt::skip]
#[path = "app_command.g.rs"]
mod app_command;
use app_command::AppCommand;
#[path = "semantic.g.rs"]
mod semantic;
mod shortcuts;
mod side_popup;
mod slider;
mod snapshot;
mod theme;
mod tooltip;
mod trace;
mod tray;
mod window_open;
mod window_toast;

use std::{mem::size_of, panic::AssertUnwindSafe, ptr};

use abi::{
    ABI_VERSION, ManagedCallbacks, NativeApi, NativeApplicationCommand,
    NativeExtensionCommand as NativeExtensionCommandAbi, NativeMenuCommand, NativeMenuRecord,
    NativeResourceCommand, NativeThemePayload, RenderArena,
};
use semantic::{
    COMMAND_DOCK_CLOSE_PANEL, COMMAND_DOCK_EXPORT_LAYOUT, COMMAND_DOCK_IMPORT_LAYOUT,
    COMMAND_DOCK_SET_REGION_OPEN, COMMAND_FOCUS_BLUR, COMMAND_FOCUS_FOCUS, COMMAND_INPUT_BLUR,
    COMMAND_INPUT_FOCUS, COMMAND_INPUT_SELECT_ALL, COMMAND_INPUT_SET_VALUE,
    COMMAND_INPUT_SET_VALUE_IF_CURRENT, COMMAND_INPUT_SET_VALUE_IF_CURRENT_WITH_RESULT,
    COMMAND_LIST_REFRESH, COMMAND_LIST_RESET, COMMAND_LIST_SCROLL_TO_ITEM, COMMAND_LIST_SPLICE,
    COMMAND_SCROLL_TO_BOTTOM, COMMAND_SCROLL_TO_LEFT, COMMAND_SCROLL_TO_OFFSET,
    COMMAND_SCROLL_TO_RIGHT, COMMAND_SCROLL_TO_TOP, COMMAND_SLIDER_SET_VALUE, RESOURCE_DOCK,
    RESOURCE_FOCUS, RESOURCE_INPUT, RESOURCE_LIST, RESOURCE_SCROLL, RESOURCE_SLIDER, SCHEMA_HASH,
};

static API: NativeApi = NativeApi {
    struct_size: NativeApi::struct_size(),
    abi_version: ABI_VERSION,
    schema_hash: SCHEMA_HASH,
    validate_render: Some(validate_render),
    run_application: Some(run_application),
    notify_view: Some(notify_view),
    dispatch_command: Some(dispatch_command),
    dispatch_application_command: Some(dispatch_application_command),
    dispatch_application_menu: Some(dispatch_application_menu),
    supports_extension: Some(supports_extension),
    dispatch_extension_command: Some(dispatch_extension_command),
    invalidate_artifacts: Some(invalidate_artifacts),
    window_presentation: Some(window_presentation),
    capabilities: if cfg!(windows) {
        3
    } else if cfg!(target_os = "macos") {
        4
    } else {
        0
    },
};

unsafe extern "C" fn window_presentation(id: u64) -> u32 {
    std::panic::catch_unwind(|| app_host::presentation(id)).unwrap_or(0)
}

pub fn api(requested_version: u32) -> *const NativeApi {
    if requested_version != ABI_VERSION {
        return ptr::null();
    }
    &API
}

unsafe extern "C" fn dispatch_extension_command(
    view_id: u64,
    command: *const NativeExtensionCommandAbi,
) -> i32 {
    std::panic::catch_unwind(AssertUnwindSafe(|| unsafe {
        dispatch_extension_command_inner(view_id, command)
    }))
    .unwrap_or(-99)
}

unsafe fn dispatch_extension_command_inner(
    view_id: u64,
    command: *const NativeExtensionCommandAbi,
) -> i32 {
    const MAX_KEY_LENGTH: i32 = 4096;
    const MAX_PAYLOAD_LENGTH: i32 = 256 * 1024 * 1024;

    let Some(command) = (unsafe { crate::pointer::as_ref(command) }) else {
        return -83;
    };
    if view_id == 0
        || command.owner_view == 0
        || command.command == 0
        || command.schema_version == 0
        || command.schema_hash == 0
        || command.reserved != 0
        || command.extension_id_length <= 0
        || command.extension_id_length > 127
        || command.extension_id.is_null()
        || command.component_kind_length <= 0
        || command.component_kind_length > 127
        || command.component_kind.is_null()
        || command.key_length <= 0
        || command.key_length > MAX_KEY_LENGTH
        || command.key.is_null()
        || command.payload_length < 0
        || command.payload_length > MAX_PAYLOAD_LENGTH
        || (command.payload_length != 0 && command.payload.is_null())
    {
        return -83;
    }

    let extension_id_bytes = unsafe {
        crate::pointer::slice(command.extension_id, command.extension_id_length as usize)
    };
    let component_kind_bytes = unsafe {
        crate::pointer::slice(
            command.component_kind,
            command.component_kind_length as usize,
        )
    };
    let key_bytes = unsafe { crate::pointer::slice(command.key, command.key_length as usize) };
    let (Ok(extension_id), Ok(component_kind), Ok(key)) = (
        std::str::from_utf8(extension_id_bytes),
        std::str::from_utf8(component_kind_bytes),
        std::str::from_utf8(key_bytes),
    ) else {
        return -84;
    };
    if !extension::valid_identifier(extension_id)
        || !extension::valid_identifier(component_kind)
        || key.bytes().any(|byte| byte < 0x20)
    {
        return -84;
    }
    if let Err(status) =
        extension::supports(extension_id, command.schema_version, command.schema_hash)
    {
        return status;
    }

    let payload = if command.payload_length == 0 {
        std::sync::Arc::<[u8]>::from([])
    } else {
        let bytes =
            unsafe { crate::pointer::slice(command.payload, command.payload_length as usize) };
        std::sync::Arc::<[u8]>::from(bytes)
    };
    let command = extension::NativeExtensionCommand {
        resource_key: extension::resource_key(
            command.owner_view,
            extension_id,
            component_kind,
            key,
            command.schema_version,
            command.schema_hash,
        ),
        command: command.command,
        flags: command.flags,
        expected_revision: command.expected_revision,
        payload,
    };
    let provider = extension::provider(extension_id)
        .expect("supports_extension succeeded without an installed provider");
    if !provider.validate_command(&command) {
        return -85;
    }
    app_host::dispatch_extension_command(view_id, command)
}

unsafe extern "C" fn supports_extension(
    id: *const u8,
    id_length: i32,
    version: u32,
    schema_hash: u64,
) -> i32 {
    std::panic::catch_unwind(AssertUnwindSafe(|| {
        if id_length <= 0 || id_length > 127 || id.is_null() || version == 0 || schema_hash == 0 {
            return -80;
        }
        let bytes = unsafe { crate::pointer::slice(id, id_length as usize) };
        let Ok(id) = std::str::from_utf8(bytes) else {
            return -80;
        };
        extension::supports(id, version, schema_hash).map_or_else(|status| status, |()| 0)
    }))
    .unwrap_or(-99)
}

unsafe extern "C" fn validate_render(arena: *const RenderArena, root: u32) -> i32 {
    // FFI entrypoints must never unwind across the C boundary; an unexpected panic in any
    // validation path degrades to a status code the caller already knows how to handle.
    std::panic::catch_unwind(AssertUnwindSafe(|| validate_render_inner(arena, root))).unwrap_or(-99)
}

fn validate_render_inner(arena: *const RenderArena, root: u32) -> i32 {
    let Some(arena) = (unsafe { crate::pointer::as_ref(arena) }) else {
        return -1;
    };
    snapshot::validate(arena, root).map_or_else(|status| status, |()| 0)
}

unsafe extern "C" fn notify_view(view_id: u64) -> i32 {
    std::panic::catch_unwind(AssertUnwindSafe(|| app_host::notify(view_id))).unwrap_or(-99)
}

unsafe extern "C" fn invalidate_artifacts(
    view_id: u64,
    keys: *const abi::NativeArtifactKey,
    count: i32,
) -> i32 {
    std::panic::catch_unwind(AssertUnwindSafe(|| {
        if count <= 0
            || keys.is_null()
            || (count as usize) > isize::MAX as usize / size_of::<abi::NativeArtifactKey>()
        {
            return -1;
        }
        let keys = unsafe { crate::pointer::slice(keys, count as usize) };
        if keys.iter().any(|key| key.source == 0 || key.artifact == 0) {
            return -2;
        }
        app_host::invalidate_artifacts(view_id, keys.to_vec())
    }))
    .unwrap_or(-99)
}

unsafe extern "C" fn dispatch_command(view_id: u64, command: *const NativeResourceCommand) -> i32 {
    std::panic::catch_unwind(AssertUnwindSafe(|| unsafe {
        dispatch_command_inner(view_id, command)
    }))
    .unwrap_or(-99)
}

unsafe fn dispatch_command_inner(view_id: u64, command: *const NativeResourceCommand) -> i32 {
    let Some(command) = (unsafe { crate::pointer::as_ref(command) }) else {
        return -50;
    };
    if command.reserved != 0
        || command.owner_view == 0
        || command.key_length <= 0
        || command.key.is_null()
        || command.data_length < 0
        || (command.data_length != 0 && command.data.is_null())
    {
        return -51;
    }
    let valid_command = match command.resource_kind {
        RESOURCE_FOCUS => matches!(command.command, COMMAND_FOCUS_FOCUS | COMMAND_FOCUS_BLUR),
        RESOURCE_SCROLL => matches!(
            command.command,
            COMMAND_SCROLL_TO_OFFSET
                | COMMAND_SCROLL_TO_TOP
                | COMMAND_SCROLL_TO_BOTTOM
                | COMMAND_SCROLL_TO_LEFT
                | COMMAND_SCROLL_TO_RIGHT
        ),
        RESOURCE_LIST => matches!(
            command.command,
            COMMAND_LIST_SCROLL_TO_ITEM
                | COMMAND_LIST_SPLICE
                | COMMAND_LIST_RESET
                | COMMAND_LIST_REFRESH
        ),
        RESOURCE_INPUT => matches!(
            command.command,
            COMMAND_INPUT_FOCUS
                | COMMAND_INPUT_BLUR
                | COMMAND_INPUT_SET_VALUE
                | COMMAND_INPUT_SELECT_ALL
                | COMMAND_INPUT_SET_VALUE_IF_CURRENT
                | COMMAND_INPUT_SET_VALUE_IF_CURRENT_WITH_RESULT
        ),
        RESOURCE_SLIDER => command.command == COMMAND_SLIDER_SET_VALUE,
        RESOURCE_DOCK => matches!(
            command.command,
            COMMAND_DOCK_CLOSE_PANEL
                | COMMAND_DOCK_SET_REGION_OPEN
                | COMMAND_DOCK_IMPORT_LAYOUT
                | COMMAND_DOCK_EXPORT_LAYOUT
        ),
        _ => false,
    };
    if !valid_command {
        return -53;
    }
    let payload_valid = match (command.resource_kind, command.command) {
        (RESOURCE_FOCUS, COMMAND_FOCUS_FOCUS | COMMAND_FOCUS_BLUR) => {
            command.data_length == 0 && command.a == 0 && command.b == 0
        }
        (RESOURCE_SCROLL, COMMAND_SCROLL_TO_OFFSET) if command.data_length == 0 => {
            if command.a >> 32 != 0 || command.b >> 32 != 0 {
                false
            } else {
                let x = f32::from_bits(command.a as u32);
                let y = f32::from_bits(command.b as u32);
                x.is_finite() && y.is_finite() && x >= 0.0 && y >= 0.0
            }
        }
        (RESOURCE_SCROLL, COMMAND_SCROLL_TO_TOP | COMMAND_SCROLL_TO_BOTTOM) => {
            command.data_length == 0 && command.a == 0 && command.b == 0
        }
        (RESOURCE_SCROLL, COMMAND_SCROLL_TO_LEFT | COMMAND_SCROLL_TO_RIGHT) => {
            command.data_length == 0 && command.a == 0 && command.b == 0
        }
        (RESOURCE_LIST, COMMAND_LIST_SCROLL_TO_ITEM) => {
            command.data_length == 0 && command.a >> 32 == 0 && command.b == 0
        }
        (RESOURCE_LIST, COMMAND_LIST_SPLICE) => command.data_length == 0 && command.a >> 32 == 0,
        (RESOURCE_LIST, COMMAND_LIST_RESET) => {
            command.data_length == 0 && command.a >> 32 == 0 && command.b == 0
        }
        (RESOURCE_LIST, COMMAND_LIST_REFRESH) => {
            command.data_length == 0 && command.a >> 32 == 0 && command.b >> 32 == 0
        }
        (RESOURCE_INPUT, COMMAND_INPUT_FOCUS | COMMAND_INPUT_BLUR | COMMAND_INPUT_SELECT_ALL) => {
            command.data_length == 0 && command.a == 0 && command.b == 0
        }
        (RESOURCE_INPUT, COMMAND_INPUT_SET_VALUE) => command.a == 0 && command.b == 0,
        (RESOURCE_INPUT, COMMAND_INPUT_SET_VALUE_IF_CURRENT) => command.a != 0 && command.b <= 3,
        (RESOURCE_INPUT, COMMAND_INPUT_SET_VALUE_IF_CURRENT_WITH_RESULT) => {
            command.a != 0 && command.b >> 2 != 0
        }
        (RESOURCE_SLIDER, COMMAND_SLIDER_SET_VALUE) => {
            let start = f32::from_bits(command.a as u32);
            let end = f32::from_bits((command.a >> 32) as u32);
            command.data_length == 0 && command.b <= 1 && start.is_finite() && end.is_finite()
        }
        // Dock panel commands carry the UTF-8 panel id as data: non-empty,
        // NUL-free, and bounded like resource keys.
        (RESOURCE_DOCK, COMMAND_DOCK_CLOSE_PANEL) => {
            command.a == 0
                && command.b == 0
                && command.data_length > 0
                && command.data_length <= 4096
        }
        (RESOURCE_DOCK, COMMAND_DOCK_SET_REGION_OPEN) => {
            command.data_length == 0 && command.a <= 2 && command.b <= 1
        }
        // Dock layout import carries the JSON document as data, bounded so a
        // corrupt sender cannot queue an unbounded retained payload.
        (RESOURCE_DOCK, COMMAND_DOCK_IMPORT_LAYOUT) => {
            command.a == 0
                && command.b == 0
                && command.data_length > 0
                && command.data_length <= (1 << 20)
        }
        (RESOURCE_DOCK, COMMAND_DOCK_EXPORT_LAYOUT) => {
            command.data_length == 0 && command.a == 0 && command.b == 0
        }
        _ => false,
    };
    if !payload_valid {
        return -54;
    }
    let key = unsafe { crate::pointer::slice(command.key, command.key_length as usize) };
    let Ok(key) = std::str::from_utf8(key) else {
        return -52;
    };
    let data = if command.data_length == 0 {
        ""
    } else {
        let bytes = unsafe { crate::pointer::slice(command.data, command.data_length as usize) };
        let Ok(data) = std::str::from_utf8(bytes) else {
            return -55;
        };
        data
    };
    if command.resource_kind == RESOURCE_DOCK
        && command.data_length != 0
        && (data.is_empty() || data.bytes().any(|byte| byte == 0))
    {
        return -55;
    }
    app_host::dispatch_command(
        view_id,
        resources::ResourceCommand::from_abi(command, key, data),
    )
}

unsafe extern "C" fn dispatch_application_command(
    application_id: u64,
    command: *const NativeApplicationCommand,
) -> i32 {
    std::panic::catch_unwind(AssertUnwindSafe(|| unsafe {
        dispatch_application_command_inner(application_id, command)
    }))
    .unwrap_or(-99)
}

unsafe fn dispatch_application_command_inner(
    application_id: u64,
    command: *const NativeApplicationCommand,
) -> i32 {
    match unsafe { decode_application_command(application_id, command) } {
        Ok(message) => app_host::dispatch_application_command(application_id, message),
        Err(status) => status,
    }
}

unsafe fn decode_application_command(
    application_id: u64,
    command: *const NativeApplicationCommand,
) -> Result<app_host::ApplicationCommand, i32> {
    let Some(command) = (unsafe { pointer::as_ref(command) }) else {
        return Err(-60);
    };
    if application_id == 0
        || command.reserved != 0
        || command.payload_length < 0
        || !pointer::valid(command.payload, command.payload_length as usize)
    {
        return Err(-61);
    }
    let id = command.window_id;
    let flags = command.flags;
    let kind = AppCommand::decode(
        command.command,
        id,
        flags,
        command.payload_version,
        command.payload_length,
    )?;
    let tray_command = matches!(kind, AppCommand::SetTray | AppCommand::RemoveTray);
    if tray_command != (command.generation != 0)
        || (!cfg!(windows) && (tray_command || flags & 0xc0 != 0))
    {
        return Err(-62);
    }
    // Scope, length and version are validated before borrowing. No encoded
    // memory escapes this call into the asynchronous application queue.
    let bytes = unsafe { pointer::slice(command.payload, command.payload_length as usize) };
    let text = || -> Result<String, i32> {
        let value = std::str::from_utf8(bytes).map_err(|_| -63)?;
        if value.contains('\0') || value.trim().is_empty() {
            return Err(-62);
        }
        Ok(value.to_owned())
    };
    use app_host::ApplicationCommand as Message;
    let message = match kind {
        AppCommand::Open => window_open::parse(id, flags, bytes)?,
        AppCommand::Close => Message::Close(id),
        AppCommand::Activate => Message::Activate(id),
        AppCommand::Minimize => Message::Minimize(id),
        AppCommand::ToggleMaximize => Message::ToggleMaximize(id),
        AppCommand::ToggleFullscreen => Message::ToggleFullscreen(id),
        AppCommand::SetTitle => Message::SetTitle {
            window_id: id,
            title: text()?,
        },
        AppCommand::Resize => {
            let (width, height) = window_open::size(bytes)?;
            Message::Resize {
                window_id: id,
                width,
                height,
            }
        }
        AppCommand::RefreshCode => Message::ManagedCodeUpdated,
        AppCommand::SetTheme => {
            if bytes.len() != size_of::<NativeThemePayload>() {
                return Err(-62);
            }
            // NativeThemePayload is a repr(C) sequence of u32s with no invalid bit patterns.
            let palette = unsafe { bytes.as_ptr().cast::<NativeThemePayload>().read_unaligned() };
            Message::SetTheme(theme::NativeTheme::from_payload(palette).ok_or(-64)?)
        }
        AppCommand::SetImageBudget => {
            let (max_bytes, max_entries) = abi::parse_image_cache_budget(bytes)?;
            Message::SetImageCacheBudget {
                max_bytes,
                max_entries,
            }
        }
        AppCommand::EvictImage => Message::EvictImage { path: text()? },
        AppCommand::ShowToast => Message::ShowToast {
            window_id: id,
            toast: window_toast::parse_post(bytes)?,
        },
        AppCommand::DismissToast => {
            // Toast IDs are opaque UTF-8 and follow the same rules as ShowToast.
            let toast_id = std::str::from_utf8(bytes).map_err(|_| -63)?;
            if !window_toast::valid_dismiss_id(toast_id) {
                return Err(-62);
            }
            Message::DismissToast {
                window_id: id,
                id: toast_id.to_owned(),
            }
        }
        AppCommand::ClearToasts => Message::ClearToasts(id),
        AppCommand::SetTray => Message::InstallTray(tray::parse(bytes)?, command.generation),
        AppCommand::RemoveTray => Message::RemoveTray(command.generation),
    };
    Ok(message)
}

unsafe extern "C" fn dispatch_application_menu(
    application_id: u64,
    command: *const NativeMenuCommand,
) -> i32 {
    std::panic::catch_unwind(AssertUnwindSafe(|| unsafe {
        dispatch_application_menu_inner(application_id, command)
    }))
    .unwrap_or(-99)
}

unsafe fn dispatch_application_menu_inner(
    application_id: u64,
    command: *const NativeMenuCommand,
) -> i32 {
    const MENU: u16 = 1;
    const ACTION: u16 = 2;
    const SEPARATOR: u16 = 3;
    const MAX_MENU_RECORDS: usize = 4096;
    const NO_PARENT: u32 = u32::MAX;

    let Some(command) = (unsafe { crate::pointer::as_ref(command) }) else {
        return -64;
    };
    if application_id == 0
        || command.reserved != 0
        || command.reserved2 != 0
        || command.generation == 0
        || command.item_length < 0
        || command.item_length as usize > MAX_MENU_RECORDS
        || (command.item_length != 0 && command.items.is_null())
    {
        return -65;
    }

    let records = if command.item_length == 0 {
        &[]
    } else {
        unsafe { crate::pointer::slice(command.items, command.item_length as usize) }
    };
    let mut children = vec![Vec::new(); records.len()];
    let mut roots = Vec::new();
    let mut titles = Vec::with_capacity(records.len());
    let mut depths = vec![1usize; records.len()];
    let mut title_bytes = 0usize;
    for (index, record) in records.iter().enumerate() {
        if record.flags != 0
            || record.reserved != 0
            || (record.title_length <= 0 && record.kind != SEPARATOR)
            || record.title_length < 0
            || (record.title_length != 0 && record.title.is_null())
            || (record.kind != MENU && record.kind != ACTION && record.kind != SEPARATOR)
        {
            return -66;
        }

        title_bytes += record.title_length as usize;
        if title_bytes > 1024 * 1024 {
            return -66;
        }
        if record.parent != NO_PARENT && (record.parent as usize) < index {
            depths[index] = depths[record.parent as usize] + 1;
        }
        if depths[index] > 33 || (record.kind == MENU && depths[index] > 32) {
            return -68;
        }
        let title = if record.title_length == 0 {
            String::new()
        } else {
            let bytes =
                unsafe { crate::pointer::slice(record.title, record.title_length as usize) };
            let Ok(title) = std::str::from_utf8(bytes) else {
                return -67;
            };
            title.to_owned()
        };
        match record.parent {
            NO_PARENT if record.kind == MENU => roots.push(index),
            NO_PARENT => return -68,
            parent if parent as usize >= index || parent as usize >= records.len() => return -68,
            parent => {
                if records[parent as usize].kind != MENU {
                    return -68;
                }
                children[parent as usize].push(index);
            }
        }
        if record.kind == ACTION && record.action_id == 0 {
            return -69;
        }
        if record.kind != ACTION && record.action_id != 0 {
            return -69;
        }
        titles.push(title);
    }

    fn build_menu(
        index: usize,
        records: &[NativeMenuRecord],
        children: &[Vec<usize>],
        titles: &[String],
    ) -> app_host::ManagedMenu {
        let items = children[index]
            .iter()
            .map(|&child| match records[child].kind {
                MENU => {
                    app_host::ManagedMenuItem::Submenu(build_menu(child, records, children, titles))
                }
                ACTION => app_host::ManagedMenuItem::Action {
                    id: records[child].action_id,
                    title: titles[child].clone(),
                },
                SEPARATOR => app_host::ManagedMenuItem::Separator,
                _ => unreachable!("menu record kind was validated"),
            })
            .collect();
        app_host::ManagedMenu {
            title: titles[index].clone(),
            items,
        }
    }

    let menus = roots
        .into_iter()
        .map(|index| build_menu(index, records, &children, &titles))
        .collect();
    app_host::dispatch_application_command(
        application_id,
        app_host::ApplicationCommand::SetMenuBar {
            menus,
            generation: command.generation,
        },
    )
}

unsafe extern "C" fn run_application(
    application_id: u64,
    callbacks: *const ManagedCallbacks,
) -> i32 {
    if application_id == 0 || !crate::pointer::valid(callbacks.cast::<u32>(), 1) {
        return -20;
    }

    // Read the declared size before trusting the full structure: a caller that only supplies a
    // prefix must not make us read past its allocation.
    let declared_size = unsafe { callbacks.cast::<u32>().read() };
    if declared_size < size_of::<ManagedCallbacks>() as u32 || !crate::pointer::valid(callbacks, 1)
    {
        return -21;
    }

    let callbacks = unsafe { *callbacks };
    if callbacks.render.is_none()
        || callbacks.click.is_none()
        || callbacks.list_render_range.is_none()
        || callbacks.dynamic_frame.is_none()
        || callbacks.control_event.is_none()
        || callbacks.application_started.is_none()
        || callbacks.window_closed.is_none()
        || callbacks.menu_action.is_none()
        || callbacks.menu_applied.is_none()
        || callbacks.render_completed.is_none()
        || callbacks.release_artifact.is_none()
        || callbacks.accept_artifact.is_none()
        || callbacks.window_placement.is_none()
        || callbacks.window_opened.is_none()
        || callbacks.application_ready.is_none()
    {
        return -21;
    }

    std::panic::catch_unwind(AssertUnwindSafe(|| {
        app_host::run(application_id, callbacks)
    }))
    .unwrap_or(-99)
}

#[cfg(test)]
mod tests {
    #[test]
    fn menu_validation_bounds_records_depth_bytes_and_generation() {
        let mut command = NativeMenuCommand {
            items: std::ptr::null(),
            item_length: 0,
            reserved: 0,
            reserved2: 0,
            generation: 0,
        };
        assert_eq!(
            unsafe { dispatch_application_menu_inner(u64::MAX, &command) },
            -65
        );
        command.generation = 1;
        command.item_length = 4097;
        assert_eq!(
            unsafe { dispatch_application_menu_inner(u64::MAX, &command) },
            -65
        );
        let mut records: Vec<_> = (0..33)
            .map(|index| NativeMenuRecord {
                parent: if index == 0 { u32::MAX } else { index - 1 },
                kind: 1,
                flags: 0,
                action_id: 0,
                title: b"x".as_ptr(),
                title_length: 1,
                reserved: 0,
            })
            .collect();
        command.items = records.as_ptr();
        command.item_length = records.len() as i32;
        assert_eq!(
            unsafe { dispatch_application_menu_inner(u64::MAX, &command) },
            -68
        );
        command.item_length = 1;
        // The byte limit must reject before attempting to read this deliberately short buffer.
        records[0].title_length = 1024 * 1024 + 1;
        assert_eq!(
            unsafe { dispatch_application_menu_inner(u64::MAX, &command) },
            -66
        );
    }
    #[test]
    fn artifact_invalidation_validates_pointer_count_and_identities() {
        let zero = super::abi::NativeArtifactKey {
            source: 0,
            artifact: 1,
        };
        unsafe {
            assert_eq!(super::invalidate_artifacts(1, std::ptr::null(), 1), -1);
            assert_eq!(super::invalidate_artifacts(1, &zero, -1), -1);
            assert_eq!(super::invalidate_artifacts(1, &zero, 0), -1);
            assert_eq!(super::invalidate_artifacts(1, &zero, 1), -2);
        }
    }
    use super::*;

    fn packet(kind: AppCommand, window_id: u64, bytes: &[u8]) -> NativeApplicationCommand {
        NativeApplicationCommand {
            window_id,
            generation: 0,
            payload: bytes.as_ptr(),
            payload_length: bytes.len() as i32,
            command: kind as u16,
            flags: 0,
            payload_version: if bytes.is_empty() { 0 } else { 1 },
            reserved: 0,
        }
    }

    #[test]
    fn protocol_rejects_retired_and_unknown_commands() {
        for id in [0, 16, 17, 18, 19, u16::MAX] {
            assert_eq!(AppCommand::decode(id, 1, 0, 0, 0), Err(-62));
        }
    }

    #[test]
    fn abi_13_payload_limits_are_inclusive() {
        for (kind, id, min, max) in [
            (AppCommand::Open, 1, 25, 4120),
            (AppCommand::Resize, 1, 8, 8),
            (AppCommand::SetTheme, 0, 80, 80),
            (AppCommand::SetTitle, 1, 1, 4096),
            (AppCommand::ShowToast, 1, 26, 20760),
            (AppCommand::DismissToast, 1, 1, 256),
            (AppCommand::SetImageBudget, 0, 24, 24),
            (AppCommand::EvictImage, 0, 1, 1048576),
            (AppCommand::SetTray, 0, 38, 1048576),
        ] {
            let decode = |length| AppCommand::decode(kind as u16, id, 0, 1, length);
            assert_eq!(decode(min), Ok(kind));
            assert_eq!(decode(max), Ok(kind));
            assert_eq!(decode(min - 1), Err(-62));
            assert_eq!(decode(max + 1), Err(-62));
        }
    }

    #[test]
    fn command_scope_shape_and_version_checked_before_delivery() {
        let send = |c: &NativeApplicationCommand| unsafe {
            dispatch_application_command_inner(u64::MAX - 1, c)
        };
        for (kind, id) in [
            (AppCommand::RefreshCode, 0),
            (AppCommand::ToggleFullscreen, 1),
            (AppCommand::ClearToasts, 1),
        ] {
            let mut cmd = packet(kind, id, &[]);
            assert_eq!(send(&cmd), -40);
            cmd.flags = 1;
            assert_eq!(send(&cmd), -62);
            cmd.flags = 0;
            cmd.window_id = 1 - id;
            assert!(matches!(send(&cmd), -61 | -62));
        }
        let mut cmd = packet(AppCommand::DismissToast, 1, b"save");
        assert_eq!(send(&cmd), -40);
        cmd.payload_version = 2;
        assert_eq!(send(&cmd), -62);
        cmd.payload_version = 1;
        cmd.payload_length = 0;
        assert_eq!(send(&cmd), -62);
        // Any ID ShowToast accepts must also be dismissable.
        let cmd = packet(AppCommand::DismissToast, 1, b" ");
        assert_eq!(send(&cmd), -40);
        let cmd = packet(AppCommand::DismissToast, 1, b"a\0b");
        assert_eq!(send(&cmd), -40);
        let mut cmd = packet(AppCommand::RemoveTray, 0, &[]);
        assert_eq!(send(&cmd), -62);
        cmd.generation = 1;
        assert_eq!(send(&cmd), if cfg!(windows) { -40 } else { -62 });
        cmd.command = AppCommand::SetTray as u16;
        cmd.payload_version = 1;
        assert_eq!(send(&cmd), -62);
        cmd.payload_length = (tray::MAX_BYTES + 1) as i32;
        assert_eq!(send(&cmd), -62);
    }

    #[test]
    fn open_validates_flags_before_delivery() {
        let mut payload: Vec<_> = [800f32, 600., 0., 0., 0., 0.]
            .into_iter()
            .flat_map(f32::to_le_bytes)
            .collect();
        payload.extend_from_slice(b"Title");
        let mut c = packet(AppCommand::Open, 1, &payload);
        for flags in [0, 16, 32, 256, 48, 512] {
            c.flags = flags;
            assert_eq!(
                unsafe { dispatch_application_command_inner(u64::MAX - 1, &c) },
                if flags == 48 || flags == 512 {
                    -62
                } else {
                    -40
                }
            );
        }
    }

    #[test]
    fn default_host_does_not_advertise_optional_extensions() {
        let id = b"gpui.net.editor";
        assert_eq!(
            unsafe { supports_extension(id.as_ptr(), id.len() as i32, 1, 1) },
            -81
        );
        assert_eq!(unsafe { supports_extension(id.as_ptr(), 128, 1, 1) }, -80);
    }

    fn dock_command(kind: u16, command: u16, a: u64, b: u64, data: &[u8]) -> NativeResourceCommand {
        // Well-formed key routing is covered elsewhere; an unknown view id
        // proves validation passed by reaching the view lookup (-30).
        static KEY: &[u8] = b"dock";
        NativeResourceCommand {
            owner_view: 1,
            resource_kind: kind,
            command,
            key: KEY.as_ptr(),
            key_length: KEY.len() as i32,
            data: data.as_ptr(),
            data_length: data.len() as i32,
            reserved: 0,
            a,
            b,
        }
    }

    #[test]
    fn focus_commands_validate_empty_payload_before_routing() {
        for kind in [COMMAND_FOCUS_FOCUS, COMMAND_FOCUS_BLUR] {
            let valid = dock_command(RESOURCE_FOCUS, kind, 0, 0, &[]);
            assert_eq!(unsafe { dispatch_command_inner(u64::MAX - 1, &valid) }, -30);
            for (a, b, data) in [(1, 0, &[][..]), (0, 1, &[][..]), (0, 0, &b"x"[..])] {
                let invalid = dock_command(RESOURCE_FOCUS, kind, a, b, data);
                assert_eq!(
                    unsafe { dispatch_command_inner(u64::MAX - 1, &invalid) },
                    -54
                );
            }
        }
    }

    #[test]
    fn conditional_input_commands_validate_revision_policies_and_utf8_before_routing() {
        for policies in 0..=3 {
            let command = dock_command(
                RESOURCE_INPUT,
                COMMAND_INPUT_SET_VALUE_IF_CURRENT,
                1,
                policies,
                b"value",
            );
            assert_eq!(
                unsafe { dispatch_command_inner(u64::MAX - 1, &command) },
                -30
            );
        }
        for (revision, policies) in [(0, 0), (0, 3), (1, 4), (1, u64::MAX)] {
            let command = dock_command(
                RESOURCE_INPUT,
                COMMAND_INPUT_SET_VALUE_IF_CURRENT,
                revision,
                policies,
                b"",
            );
            assert_eq!(
                unsafe { dispatch_command_inner(u64::MAX - 1, &command) },
                -54
            );
        }
        let command = dock_command(
            RESOURCE_INPUT,
            COMMAND_INPUT_SET_VALUE_IF_CURRENT,
            1,
            0,
            &[0xff],
        );
        assert_eq!(
            unsafe { dispatch_command_inner(u64::MAX - 1, &command) },
            -55
        );
    }

    #[test]
    fn dock_controller_commands_validate_shape_before_routing() {
        // -30 is the unknown-view status: validation passed, routing failed.
        let panel = b"editor";
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_CLOSE_PANEL, 0, 0, panel),
                )
            },
            -30
        );
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_SET_REGION_OPEN, 1, 1, &[]),
                )
            },
            -30
        );
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_IMPORT_LAYOUT, 0, 0, b"{}"),
                )
            },
            -30
        );
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_EXPORT_LAYOUT, 0, 0, &[]),
                )
            },
            -30
        );

        assert_eq!(
            unsafe {
                dispatch_command_inner(u64::MAX - 1, &dock_command(RESOURCE_DOCK, 44, 0, 0, &[]))
            },
            -53
        );
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_CLOSE_PANEL, 0, 0, &[]),
                )
            },
            -54
        );
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_CLOSE_PANEL, 1, 0, panel),
                )
            },
            -54
        );
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_SET_REGION_OPEN, 3, 0, &[]),
                )
            },
            -54
        );
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_SET_REGION_OPEN, 0, 2, &[]),
                )
            },
            -54
        );
        assert_eq!(
            unsafe {
                dispatch_command_inner(
                    u64::MAX - 1,
                    &dock_command(RESOURCE_DOCK, COMMAND_DOCK_CLOSE_PANEL, 0, 0, b"a\0b"),
                )
            },
            -55
        );
    }

    #[test]
    fn acknowledged_input_commands_validate_request_ids_and_revisions() {
        for (revision, packed, expected) in [
            (1, 4, -30),
            (u64::MAX, u64::MAX, -30),
            (0, 4, -54),
            (1, 0, -54),
            (1, 3, -54),
        ] {
            let command = dock_command(
                RESOURCE_INPUT,
                COMMAND_INPUT_SET_VALUE_IF_CURRENT_WITH_RESULT,
                revision,
                packed,
                b"text",
            );
            assert_eq!(
                unsafe { dispatch_command_inner(u64::MAX - 1, &command) },
                expected
            );
        }
        let command = dock_command(
            RESOURCE_INPUT,
            COMMAND_INPUT_SET_VALUE_IF_CURRENT_WITH_RESULT,
            1,
            4,
            &[0xff],
        );
        assert_eq!(
            unsafe { dispatch_command_inner(u64::MAX - 1, &command) },
            -55
        );
    }
}
