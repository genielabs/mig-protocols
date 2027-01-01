using System;
using System.Collections.Generic;
using System.Net;
using MIG.Interfaces.Protocols;
using NUnit.Framework;
using OpenSource.UPnP;

namespace MIG.Protocols.Tests;

public class UpnpDiscoveryTests
{
    private static readonly Uri Root = new("http://tv.invalid/dmr");
    private static readonly Uri Scpd = new(Root, "/AVTransport_1.xml");
    private static readonly IPEndPoint Endpoint = new(IPAddress.Loopback, 1900);
    private readonly List<UpnpSmartControlPoint.Discovery> attempts = new();
    private UpnpSmartControlPoint point = null!;

    [SetUp]
    public void Setup()
    {
        attempts.Clear();
        point = new UpnpSmartControlPoint(attempts.Add);
    }

    [TearDown]
    public void Shutdown()
    {
        // Embedded test doubles have no Intel control-point web server to detach.
        point.DeviceTable.Clear();
        point.ShutDown();
    }

    private void Search(Uri location) =>
        point.UPnPControlPointSearchSink(Endpoint, Endpoint, location, "tv", "upnp:rootdevice", 900);

    private void Notify(bool alive) =>
        point.SSDPNotifySink(Endpoint, Endpoint, Root, alive, "tv", "upnp:rootdevice", 900, null!);

    private static UPnPDevice Device(Uri root, string udn = "tv")
    {
        var device = UPnPDevice.CreateEmbeddedDevice(1.0, udn);
        device.StandardDeviceType = "MediaRenderer";
        device.LocationURL = root.AbsoluteUri;
        return device;
    }

    // Model IntelUPnP's final callback. With services it contains whichever
    // SCPD finished last. Without services it contains the root descriptor.
    [TestCase(0, "/dmr")]
    [TestCase(1, "/AVTransport_1.xml")]
    [TestCase(3, "/RenderingControl_1.xml")]
    [TestCase(3, "/ConnectionManager_1.xml")]
    [TestCase(3, "/AVTransport_1.xml")]
    public void AcceptsRootRegardlessOfLastDocument(int services, string last)
    {
        Search(Root);
        Notify(true);
        Assert.That(attempts, Has.Count.EqualTo(1));
        var device = Device(Root);
        device.Services = new UPnPService[services];
        for (int n = 0; n < services; n++)
            device.Services[n] = new UPnPService(1.0, "test" + n, "urn:schemas-upnp-org:service:Test:1", true, null!);
        attempts[0].Completed(null!, device, new Uri(Root, last));
        Assert.That(point.GetCurrentDevices(), Is.EqualTo(new[] { device }));
    }

    [TestCase("failure")]
    [TestCase("timeout")]
    [TestCase("byebye")]
    public void LateResultsCannotReplaceOrCancelANewerAttempt(string reason)
    {
        Notify(true);
        var old = attempts[0];
        if (reason == "failure") old.Failed(null!, Scpd, new Exception(), "tv");
        else if (reason == "byebye") Notify(false);
        else old.Expire();
        Search(Root);
        Assert.That(attempts, Has.Count.EqualTo(2));
        old.Failed(null!, Scpd, new Exception(), "tv");
        old.Completed(null!, Device(Root), Scpd);
        old.Expire();
        Assert.That(point.GetCurrentDevices(), Is.Empty);
        var current = Device(Root);
        attempts[1].Completed(null!, current, Scpd);
        Assert.That(point.GetCurrentDevices(), Is.EqualTo(new[] { current }));
    }

    [Test]
    public void RejectsWrongIdentityAndAllowsRetryAfterRelocation()
    {
        Search(Root);
        var other = new Uri("http://another.invalid/dmr");
        Search(other);
        attempts[0].Completed(null!, Device(Root), Root);
        attempts[1].Completed(null!, Device(Root), other);
        Assert.That(point.GetCurrentDevices(), Is.Empty);
        Search(other);
        attempts[2].Completed(null!, Device(other, "different"), other);
        Assert.That(point.GetCurrentDevices(), Is.Empty);
        Search(other);
        attempts[3].Completed(null!, Device(other), new Uri(other, "/service.xml"));
        Assert.That(point.GetCurrentDevices(), Has.Length.EqualTo(1));
    }

    [Test]
    public void ShutdownInvalidatesPendingCallbacks()
    {
        Search(Root);
        point.ShutDown();
        attempts[0].Completed(null!, Device(Root), Scpd);
        Assert.That(point.GetCurrentDevices(), Is.Empty);
    }
}

