using Gpui;

namespace Gpui.Tests;

public sealed class MenuImmutabilityRegressionTests
{
    [Fact]
    public void MenuItemsCannotBeMutatedThroughTheExposedCollection()
    {
        var item = MenuItem.Command("Original", static () => { });
        var menu = new Menu("File", item);
        var exposed = Assert.IsAssignableFrom<IList<MenuItem>>(menu.Items);

        Assert.True(exposed.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => exposed[0] = MenuItem.Submenu(menu));
        Assert.Same(item, menu.Items[0]);
    }

    [Fact]
    public void MenuStillCopiesTheCallerArray()
    {
        var original = MenuItem.Command("Original", static () => { });
        var supplied = new[] { original };
        var menu = new Menu("File", supplied);
        supplied[0] = MenuItem.Separator();

        Assert.Same(original, menu.Items[0]);
    }
}
