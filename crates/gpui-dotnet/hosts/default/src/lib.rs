use gpui_dotnet::abi::NativeApi;

#[unsafe(no_mangle)]
pub extern "C" fn gpui_dotnet_get_api(requested_version: u32) -> *const NativeApi {
    gpui_dotnet::api(requested_version)
}
