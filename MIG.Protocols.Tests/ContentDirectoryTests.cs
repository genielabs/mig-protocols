using System;
using System.Text.Json;
using MIG.Interfaces.Protocols;
using NUnit.Framework;
using OpenSource.UPnP;
using Commands = MIG.Interfaces.Protocols.UPnP.Commands;

namespace MIG.Protocols.Tests;

public class ContentDirectoryTests
{
    private static MigInterfaceCommand Request(string options) =>
        new MigInterfaceCommand("Protocols.UPnP/nas/AvMedia.BrowsePage/" + options);

    private const string Didl = """
        <DIDL-Lite xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:upnp="urn:schemas-upnp-org:metadata-1-0/upnp/">
        <item id="a&quot;b"><dc:title>One "two" \ three</dc:title><upnp:class>object.item.videoItem</upnp:class>
        <res protocolInfo="http-get:*:video/webm:*">http://nas/file</res></item></DIDL-Lite>
        """;

    private static void Reply(UPnPArgument[] args, string xml, uint count = 1)
    {
        args[6].DataValue = xml;
        args[7].DataValue = count;
        args[8].DataValue = 15u;
        args[9].DataValue = 42u;
    }

    [Test]
    public void PagePreservesCountersAndEscapesStrings()
    {
        var result = ContentDirectory.Execute(Commands.AvMedia_BrowsePage, Request("a%2Fb/5/10"), (action, args) => {
            Assert.That(action, Is.EqualTo("Browse"));
            Assert.That(args[0].DataValue, Is.EqualTo("a/b"));
            Assert.That(args[3].DataValue, Is.EqualTo(5u));
            Assert.That(args[4].DataValue, Is.EqualTo(10u));
            Reply(args, Didl);
        });
        using var doc = JsonDocument.Parse((string)result);
        var page = doc.RootElement;
        Assert.That(page.GetProperty("TotalMatches").GetInt32(), Is.EqualTo(15));
        Assert.That(page.GetProperty("NumberReturned").GetInt32(), Is.EqualTo(1));
        Assert.That(page.GetProperty("UpdateID").GetInt32(), Is.EqualTo(42));
        var entry = page.GetProperty("Items")[0];
        Assert.That(entry.GetProperty("Id").GetString(), Is.EqualTo("a\"b"));
        Assert.That(entry.GetProperty("Title").GetString(), Is.EqualTo("One \"two\" \\ three"));
    }

    [Test]
    public void LegacyShapes()
    {
        var result = ContentDirectory.Execute(Commands.AvMedia_Browse, Request("0"), (_, args) => {
            Assert.That(args[4].DataValue, Is.EqualTo(0u));
            Reply(args, Didl);
        });
        using var doc = JsonDocument.Parse((string)result);
        Assert.That(doc.RootElement[0].GetProperty("ProtocolInfo").GetString(), Is.EqualTo("http-get:*:video/webm:*"));
        var item = ContentDirectory.Execute(Commands.AvMedia_GetItem, Request("x"), (_, args) => Reply(args, Didl));
        using var details = JsonDocument.Parse((string)item);
        Assert.That(details.RootElement.GetProperty("item").GetProperty("@id").GetString(), Is.EqualTo("a\"b"));
        var uri = ContentDirectory.Execute(Commands.AvMedia_GetUri, Request("x"), (_, args) => Reply(args, Didl));
        Assert.That(((ResponseText)uri).ResponseValue, Is.EqualTo("http://nas/file"));
    }

    [TestCase("0/0/0")]
    [TestCase("0/0")]
    [TestCase("0/-1/5")]
    public void InvalidPageDoesNotInvoke(string options)
    {
        bool called = false;
        var response = ContentDirectory.Execute(Commands.AvMedia_BrowsePage, Request(options), (_, _) => called = true);
        Assert.That(called, Is.False);
        Assert.That(((ResponseStatus)response).Status, Is.EqualTo(Status.Error));
    }

    [Test]
    public void DoesNotConfuseFailuresAndEmptyFolders()
    {
        object Browse(Action<string, UPnPArgument[]> handler) =>
            ContentDirectory.Execute(Commands.AvMedia_BrowsePage, Request("0/0/10"), handler);
        Assert.That(((ResponseStatus)Browse((_, _) => throw new TimeoutException())).Message, Does.Contain("timeout"));
        Assert.That(((ResponseStatus)Browse((_, a) => Reply(a, "<bad"))).Message, Does.Contain("XML"));
        Assert.That(((ResponseStatus)Browse((_, a) => Reply(a, Didl, 2))).Status, Is.EqualTo(Status.Error));
        var empty = Browse((_, a) => { Reply(a, "<DIDL-Lite/>", 0); a[8].DataValue = 0u; });
        using var doc = JsonDocument.Parse((string)empty);
        Assert.That(doc.RootElement.GetProperty("Items").GetArrayLength(), Is.Zero);
    }

    [Test]
    public void SystemUpdateId()
    {
        var result = ContentDirectory.Execute(Commands.AvMedia_GetSystemUpdateID, Request(""), (action, args) => {
            Assert.That(action, Is.EqualTo("GetSystemUpdateID"));
            args[0].DataValue = uint.MaxValue;
        });
        using var doc = JsonDocument.Parse((string)result);
        Assert.That(doc.RootElement.GetProperty("SystemUpdateID").GetUInt32(), Is.EqualTo(uint.MaxValue));
    }
}
