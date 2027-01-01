using System.Collections.Generic;
using System.Text.Json;
using NUnit.Framework;
using OpenSource.UPnP;
using Protocol = MIG.Interfaces.Protocols.UPnP;
using Data = MIG.Interfaces.Protocols.UpnpModuleData;

namespace MIG.Protocols.Tests;

public class UpnpLifecycleTests
{
    private static UPnPDevice Renderer(string name)
    {
        var device = UPnPDevice.CreateEmbeddedDevice(1.0, "tv");
        device.StandardDeviceType = "MediaRenderer";
        device.FriendlyName = name;
        return device;
    }

    [Test]
    public void RegistrationPrecedesOnlineAndRediscoveryReplacesTheHolder()
    {
        var protocol = new Protocol();
        var events = new List<string>();
        protocol.InterfaceModulesChanged += (_, _) =>
        {
            if (protocol.GetModules().Exists(m => m.Address == "tv")) events.Add("registered");
        };
        protocol.InterfacePropertyChanged += (_, args) =>
        {
            var e = args.EventData;
            if (e.Property == "UPnP.Status" || e.Property == "UPnP.FriendlyName")
                events.Add(e.Value.ToString()!);
        };
        var first = Renderer("Old");
        var second = Renderer("New");
        protocol.RegisterDevice(first);
        Assert.That(events, Is.EqualTo(new[] { "registered", "online", "Old" }));
        protocol.MarkUnavailable(first, false);
        Assert.That(events, Does.Contain("offline"));
        events.Clear();
        protocol.RegisterDevice(second);
        protocol.MarkUnavailable(first, true);
        protocol.MarkUnavailable(first, false);
        Assert.That(events, Is.EqualTo(new[] { "registered", "online", "New" }));
        var modules = protocol.GetModules();
        Assert.That(modules, Has.Count.EqualTo(1));
        Assert.That(((Data)modules[0].CustomData).Holder.Device, Is.SameAs(second));
        modules.Clear();
        protocol.MarkUnavailable(second, true);
        Assert.That(events, Does.Contain("expired"));
        Assert.That(protocol.GetModules(), Has.Count.EqualTo(1));
    }

    [Test]
    public void MissingDeviceServiceAndUnknownCommandsCannotReportSuccess()
    {
        var protocol = new Protocol();
        var play = new MigInterfaceCommand("Protocols.UPnP/tv/AvMedia.Play");
        var unknown = new MigInterfaceCommand("Protocols.UPnP/tv/AvMedia.Unknown");
        Assert.That(((ResponseStatus)protocol.InterfaceControl(play)).Status, Is.EqualTo(Status.Error));
        var device = Renderer("TV");
        var result = (ResponseStatus)protocol.ExecuteCommand(play, device);
        Assert.That(result.Status, Is.EqualTo(Status.Error));
        Assert.That(result.Message, Does.Contain("AVTransport"));
        Assert.That(((ResponseStatus)protocol.ExecuteCommand(unknown, device)).Status, Is.EqualTo(Status.Error));
    }

    [TestCase("")]
    [TestCase("NOT_IMPLEMENTED")]
    [TestCase("<broken")]
    [TestCase("<DIDL-Lite/>")]
    public void MissingMetadataIsOptional(string value) =>
        Assert.That(Protocol.GetJsonFromXmlItem(value), Is.Empty);

    [Test]
    public void ValidMetadataKeepsTheLegacyNestedJsonString()
    {
        var text = Protocol.GetJsonFromXmlItem("<DIDL-Lite><item id='1'><title>A &amp; B</title></item></DIDL-Lite>");
        using var doc = JsonDocument.Parse(text);
        Assert.That(doc.RootElement.GetProperty("item").GetProperty("title").GetString(), Is.EqualTo("A & B"));
    }
}

