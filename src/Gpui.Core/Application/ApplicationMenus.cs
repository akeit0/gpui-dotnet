namespace Gpui;

public sealed class ApplicationMenus
{
    private readonly Application _app;

    internal ApplicationMenus(Application app) => _app = app;

    /// <summary>Replace the application menu. Rejected updates preserve the previous generation.</summary>
    public void Set(params GpuiMenu[] menus)
    {
        ArgumentNullException.ThrowIfNull(menus);
        var copy = menus.ToArray();
        if (copy.Any(menu => menu is null))
            throw new ArgumentException(
                "Menu definitions cannot contain null entries.",
                nameof(menus)
            );
        GpuiMenu.Validate(copy, nameof(menus));
        _app.Publish(host => host?.SetMenuBar(copy), _ => Current = copy);
    }

    internal GpuiMenu[]? Current { get; private set; }
}
