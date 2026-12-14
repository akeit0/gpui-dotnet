//! Application commands share a platform-independent, validated wire format.
#[cfg(windows)]
mod win32;
#[cfg(windows)]
pub(crate) use win32::*;

#[cfg(not(windows))]
mod unsupported {
    pub(crate) fn installed() -> bool {
        false
    }
    pub(crate) fn try_hide(_: u64, _: &gpui::Window) -> bool {
        false
    }
    pub(crate) fn remember_hidden(_: u64, _: &gpui::Window) {}
    pub(crate) fn restore(_: u64) {}
    pub(crate) fn minimize_hidden(_: u64) -> bool {
        false
    }
    pub(crate) fn toggle_hidden_maximize(_: u64) -> bool {
        false
    }
    pub(crate) fn forget(_: u64) {}
    pub(crate) fn remove() {}
    pub(crate) fn install(
        _: u64,
        _: super::TrayDescriptor,
        _: crate::abi::ManagedCallbacks,
    ) -> i32 {
        -62
    }
}
#[cfg(not(windows))]
pub(crate) use unsupported::*;

/// Drop on the event-loop thread, including when startup unwinds.
pub(crate) struct Session;
impl Drop for Session {
    fn drop(&mut self) {
        remove();
    }
}

const PAYLOAD_VERSION: u32 = 1;

pub(crate) const MAX_BYTES: usize = 1 << 20;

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

fn take<'a>(bytes: &mut &'a [u8], len: usize) -> Result<&'a [u8], i32> {
    let (head, rest) = bytes.split_at_checked(len).ok_or(-62)?;
    *bytes = rest;
    Ok(head)
}

fn number(bytes: &mut &[u8]) -> Result<u32, i32> {
    Ok(u32::from_le_bytes(take(bytes, 4)?.try_into().unwrap()))
}

fn string(bytes: &mut &[u8], len: u32) -> Result<String, i32> {
    let value = std::str::from_utf8(take(bytes, len as usize)?).map_err(|_| -63)?;
    if value.contains('\0') {
        return Err(-63);
    }
    Ok(value.to_owned())
}

pub(crate) fn parse(mut bytes: &[u8]) -> Result<TrayDescriptor, i32> {
    if bytes.len() > MAX_BYTES || number(&mut bytes)? != PAYLOAD_VERSION {
        return Err(-62);
    }
    let count = number(&mut bytes)?;
    let tooltip_length = number(&mut bytes)?;
    let path_length = number(&mut bytes)?;
    if !(1..=64).contains(&count) || take(&mut bytes, 8)? != [0; 8] {
        return Err(-62);
    }

    let tooltip = string(&mut bytes, tooltip_length)?;
    if tooltip.is_empty() || tooltip.encode_utf16().count() > 127 {
        return Err(-62);
    }
    let icon_path = string(&mut bytes, path_length)?;
    let mut items = Vec::with_capacity(count as usize);
    for _ in 0..count {
        let action_id = u64::from_le_bytes(take(&mut bytes, 8)?.try_into().unwrap());
        let len = number(&mut bytes)?;
        if action_id == 0
            || len == 0
            || items
                .iter()
                .any(|item: &TrayItem| item.action_id == action_id)
        {
            return Err(-62);
        }
        items.push(TrayItem {
            action_id,
            label: string(&mut bytes, len)?,
        });
    }
    if !bytes.is_empty() {
        return Err(-62);
    }
    Ok(TrayDescriptor {
        tooltip,
        icon_path,
        items,
    })
}

#[cfg(test)]
mod tests {
    use super::*;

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

    #[test]
    fn rejects_duplicate_actions_empty_labels_trailing_and_truncated_data() {
        assert_eq!(parse(&encode("t", "", &[(1, "a"), (1, "b")], 0)), Err(-62));
        assert_eq!(parse(&encode("t", "", &[(1, "")], 0)), Err(-62));
        let mut bytes = encode("t", "", &[(1, "a")], 0);
        for end in 0..bytes.len() {
            assert!(parse(&bytes[..end]).is_err());
        }
        bytes.push(0);
        assert_eq!(parse(&bytes), Err(-62));
    }

    #[test]
    fn parses_valid_payload() {
        let bytes = encode(
            "定时关机",
            "C:/app.ico",
            &[
                (0x7472_0000_0000_0001, "显示主窗口"),
                (0x7472_0000_0000_0002, "退出"),
            ],
            0,
        );
        let descriptor = parse(&bytes).unwrap();
        assert_eq!(descriptor.tooltip, "定时关机");
        assert_eq!(descriptor.icon_path, "C:/app.ico");
        assert_eq!(descriptor.items.len(), 2);
        assert_eq!(descriptor.items[0].label, "显示主窗口");
        assert_eq!(descriptor.items[1].action_id, 0x7472_0000_0000_0002);
    }

    #[test]
    fn rejects_bad_version_reserved_or_empty_items() {
        let mut bytes = encode("t", "i", &[(1, "a")], 0);
        bytes[0..4].copy_from_slice(&99u32.to_le_bytes());
        assert_eq!(parse(&bytes), Err(-62));

        let bytes = encode("t", "i", &[(1, "a")], 7);
        assert_eq!(parse(&bytes), Err(-62));

        let bytes = encode("t", "i", &[], 0);
        assert_eq!(parse(&bytes), Err(-62));
    }

    #[test]
    fn rejects_zero_action_id_and_truncated_items() {
        let bytes = encode("t", "i", &[(0, "a")], 0);
        assert_eq!(parse(&bytes), Err(-62));

        let mut bytes = encode("t", "i", &[(1, "abc")], 0);
        bytes.pop();
        assert_eq!(parse(&bytes), Err(-62));
    }

    #[test]
    fn rejects_nul_in_strings_and_tooltip_over_capacity() {
        let mut bytes = encode("t", "i", &[(1, "ab")], 0);
        let last = bytes.len() - 1;
        bytes[last] = 0;
        assert_eq!(parse(&bytes), Err(-63));

        let long_tooltip = "😀".repeat(64);
        let bytes = encode(&long_tooltip, "i", &[(1, "a")], 0);
        assert_eq!(parse(&bytes), Err(-62));
    }
}
