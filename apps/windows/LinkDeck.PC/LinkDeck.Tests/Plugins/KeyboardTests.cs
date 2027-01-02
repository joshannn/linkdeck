using LinkDeck.Core.Helpers;
using Xunit;

namespace LinkDeck.Tests.Plugins;

public class KeyboardTests
{
    [Theory]
    [InlineData("HOME", 0x24, true)]
    [InlineData("LEFT", 0x25, true)]
    [InlineData("PGDN", 0x22, true)]
    [InlineData("ESC", 0x1B, false)]
    [InlineData("F5", 0x74, false)]
    [InlineData("BACKSPACE", 0x08, false)]
    [InlineData("t", 0x54, false)]
    public void ModifiersSurroundKeyInOrder(string key, int code, bool extended)
    {
        var events = InputSimulator.ComboEvents(key, ["ctrl", "shift"]);
        Assert.Equal(new[] { 17, 16, code, code, 16, 17 }, events.Select(e => (int)e.Key));
        Assert.Equal(new[] { false, false, false, true, true, true }, events.Select(e => e.Up));
        Assert.Equal(extended, events[2].Extended);
        Assert.Equal(extended, events[3].Extended);
    }

    [Fact]
    public void WindowsKeyIsExtendedAndInvalidCombinationsDoNothing()
    {
        var events = InputSimulator.ComboEvents("RIGHT", ["win", "windows"]);
        Assert.Equal(4, events.Length);
        Assert.All(events, e => Assert.True(e.Extended));
        Assert.Empty(InputSimulator.ComboEvents("unknown", ["ctrl"]));
        Assert.Empty(InputSimulator.ComboEvents("A", ["unknown"]));
    }
}
