use crate::app_host::{ApplicationCommand, WindowInitialState, WindowTitleBarStyle};

fn scalar(bytes: &[u8], offset: usize) -> Result<f32, i32> {
    let raw = bytes.get(offset..offset + 4).ok_or(-62)?;
    let value = f32::from_le_bytes(raw.try_into().unwrap());
    value.is_finite().then_some(value).ok_or(-62)
}

pub(crate) fn size(bytes: &[u8]) -> Result<(f32, f32), i32> {
    let width = scalar(bytes, 0)?;
    let height = scalar(bytes, 4)?;
    if width <= 0. || height <= 0. {
        return Err(-62);
    }
    Ok((width, height))
}

pub(crate) fn parse(window_id: u64, flags: u16, bytes: &[u8]) -> Result<ApplicationCommand, i32> {
    if !(25..=4120).contains(&bytes.len()) {
        return Err(-62);
    }
    let (width, height) = size(bytes)?;
    let (x, y) = (scalar(bytes, 8)?, scalar(bytes, 12)?);
    let positioned = flags & 1 != 0;
    if !positioned && (x != 0. || y != 0.) {
        return Err(-62);
    }
    let fixed_size = flags & 256 != 0;
    let minimum_size = if bytes[16..24] == [0; 8] {
        None
    } else {
        let (w, h) = size(&bytes[16..])?;
        if fixed_size || w > width || h > height {
            return Err(-62);
        }
        Some((w, h))
    };
    let title = std::str::from_utf8(&bytes[24..]).map_err(|_| -63)?;
    if title.trim().is_empty() || title.contains('\0') {
        return Err(-62);
    }
    Ok(ApplicationCommand::Open {
        window_id,
        title: title.to_owned(),
        width,
        height,
        left: positioned.then_some(x),
        top: positioned.then_some(y),
        activate: flags & 2 != 0,
        start_hidden: flags & 64 != 0,
        close_to_tray: flags & 128 != 0,
        fixed_size,
        minimum_size,
        title_bar_style: match flags >> 2 & 3 {
            0 => WindowTitleBarStyle::System,
            1 => WindowTitleBarStyle::Custom,
            2 => WindowTitleBarStyle::Hidden,
            _ => return Err(-62),
        },
        initial_state: match flags >> 4 & 3 {
            0 => WindowInitialState::Normal,
            1 => WindowInitialState::Maximized,
            2 => WindowInitialState::Fullscreen,
            _ => return Err(-62),
        },
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn open_validates_geometry_and_title() {
        let mut bytes: Vec<u8> = [800f32, 600., 0., 0., 480., 320.]
            .into_iter()
            .flat_map(f32::to_le_bytes)
            .collect();
        assert!(parse(1, 0, &bytes).is_err());
        bytes.extend_from_slice("東京".as_bytes());
        assert!(
            matches!(parse(1,0,&bytes),Ok(ApplicationCommand::Open{minimum_size:Some((480.,320.)),title,..}) if title=="東京")
        );
        assert!(parse(1, 256, &bytes).is_err());
        for value in [400f32, f32::NAN, f32::INFINITY, 0., -1.] {
            bytes[..4].copy_from_slice(&value.to_le_bytes());
            assert!(parse(1, 0, &bytes).is_err());
        }
    }
}
