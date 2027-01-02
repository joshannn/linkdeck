using System;
using System.Collections.Generic;
using LinkDeck.Core.Plugins;
using Xunit;

namespace LinkDeck.Tests.Plugins;

public class NotificationRoutesTests
{
    private readonly object _first = new(), _second = new();
    private readonly List<string> _removed = new();
    private readonly MirroredNotification _alert = new("42", "App", "Title", "First", true, DateTime.UtcNow);
    private readonly NotificationRoutes<object> _routes = new();

    [Fact]
    public void SameKeyFromTwoPhonesHasIndependentButtonsAndDismissal()
    {
        var a = _routes.Post(_first, _alert, _removed.Add)!;
        var b = _routes.Post(_second, _alert, _removed.Add)!;
        Assert.NotEqual(a.Tag, b.Tag);
        _routes.Dismiss(_first, _alert.Id, _removed.Add);
        Assert.Equal(a.Tag, Assert.Single(_removed));
        Assert.Null(_routes.Resolve(a.ActionId, true, _ => true));
        Assert.Same(_second, _routes.Resolve(b.ActionId, true, _ => true)!.Owner);
    }

    [Fact]
    public void DuplicateIsSilentAndUpdateReplacesButtonsOnSameToast()
    {
        var a = _routes.Post(_first, _alert, _removed.Add)!;
        Assert.Null(_routes.Post(_first, _alert with { Timestamp = _alert.Timestamp.AddSeconds(2) }, _removed.Add));
        var b = _routes.Post(_first, _alert with { Text = "Updated", IsRepliable = false }, _removed.Add)!;
        Assert.Equal(a.Tag, b.Tag);
        Assert.Null(_routes.Resolve(a.ActionId, false, _ => true));
        Assert.Null(_routes.Resolve(b.ActionId, true, _ => true));
        Assert.Null(_routes.Resolve(b.ActionId, false, _ => false));
        Assert.Same(b, _routes.Resolve(b.ActionId, false, _ => true));
    }

    [Fact]
    public void DisconnectRetiresButtonsEvenWhenReplacementHasSameKey()
    {
        var a = _routes.Post(_first, _alert, _removed.Add)!;
        var b = _routes.Post(_second, _alert, _removed.Add)!;
        _routes.Prune(owner => owner == _second, _removed.Add);
        Assert.Equal(a.Tag, Assert.Single(_removed));
        Assert.Null(_routes.Resolve(a.ActionId, true, _ => true));
        Assert.Same(b, _routes.Resolve(b.ActionId, true, _ => true));
    }

    [Fact]
    public void CapacityEvictsOldestAndRetiresItsActions()
    {
        var routes = new NotificationRoutes<object>(1);
        var a = routes.Post(_first, _alert, _removed.Add)!;
        routes.Post(_second, _alert, _removed.Add);
        Assert.Equal(a.Tag, Assert.Single(_removed));
        Assert.Null(routes.Resolve(a.ActionId, true, _ => true));
    }
}
