namespace Gpui;

public sealed class ApplicationMenus
{
    private readonly Application _app;

    internal ApplicationMenus(Application app) => _app = app;

    /// <summary>Replace the application menu. Rejected updates preserve the previous generation.</summary>
    public void Set(params Menu[] menus)
    {
        ArgumentNullException.ThrowIfNull(menus);
        var copy = menus.ToArray();
        if (copy.Any(menu => menu is null))
            throw new ArgumentException(
                "Menu definitions cannot contain null entries.",
                nameof(menus)
            );
        Menu.Validate(copy, nameof(menus));
        _app.Publish(
            host => host?.SetMenuBar(copy),
            host =>
            {
                if (host is null && Current is null)
                    _app.RequireStartupSlot("SetMenuBar");
                Current = copy;
            }
        );
    }

    internal Menu[]? Current { get; private set; }
}
