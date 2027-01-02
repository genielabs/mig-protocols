/*
  This file is part of MIG (https://github.com/genielabs/mig-service-dotnet)

  Copyright (2012-2018) G-Labs (https://github.com/genielabs)

  Licensed under the Apache License, Version 2.0 (the "License");
  you may not use this file except in compliance with the License.
  You may obtain a copy of the License at

    http://www.apache.org/licenses/LICENSE-2.0

  Unless required by applicable law or agreed to in writing, software
  distributed under the License is distributed on an "AS IS" BASIS,
  WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
  See the License for the specific language governing permissions and
  limitations under the License.
*/

/*
 *     Author: Generoso Martello <gene@homegenie.it>
 *     Project Homepage: https://github.com/genielabs/mig-service-dotnet
 */

using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;
using MIG.Config;
using MIG.Interfaces.HomeAutomation.Commons;
using MIG.Utility;
using OpenSource.UPnP;
using OpenSource.Utilities;

namespace MIG.Interfaces.Protocols
{

    public class UPnP : MigInterface
    {

        #region Private fields

        private UpnpSmartControlPoint controlPoint;
        private UPnPControlPoint _uPnPControlPoint;
        private bool isConnected;
        private readonly object deviceOperationLock = new object();
        private readonly List<InterfaceModule> modules = new List<InterfaceModule>();
        //private UPnPDevice localDevice;

        #endregion

        #region MigInterface API commands

        public enum Commands
        {
            NotSet,

            Control_On,
            Control_Off,
            Control_Level,
            Control_Toggle,

            AvMedia_Browse,
            AvMedia_GetItem,
            AvMedia_GetUri,
            AvMedia_SetUri,
            AvMedia_GetTransportInfo,
            AvMedia_GetMediaInfo,
            AvMedia_GetPositionInfo,

            AvMedia_Play,
            AvMedia_Pause,
            AvMedia_Stop,
            AvMedia_Seek,

            AvMedia_Prev,
            AvMedia_Next,
            AvMedia_SetNext,

            AvMedia_GetMute,
            AvMedia_SetMute,
            AvMedia_GetVolume,
            AvMedia_SetVolume,
            AvMedia_BrowsePage,
            AvMedia_GetSystemUpdateID
        }

        #endregion

        #region MIG Interface members

        public event InterfaceModulesChangedEventHandler InterfaceModulesChanged;
        public event InterfacePropertyChangedEventHandler InterfacePropertyChanged;

        public string Domain
        {
            get
            {
                string ifacedomain = GetType().Namespace;
                ifacedomain = ifacedomain.Substring(ifacedomain.LastIndexOf(".") + 1) + "." + GetType().Name;
                return ifacedomain;
            }
        }

        public bool IsEnabled { get; set; }

        public List<Option> Options { get; set; }

        public void OnSetOption(Option option)
        {
            if (IsEnabled)
                Connect();
        }

        public List<InterfaceModule> GetModules()
        {
            // The host may enumerate this snapshot while discovery continues.
            lock (modules) return new List<InterfaceModule>(modules);
        }

        public bool IsConnected
        {
            get { return isConnected; }
        }

        public bool Connect()
        {
            if (controlPoint == null)
            {
                controlPoint = new UpnpSmartControlPoint(false);
                controlPoint.OnAddedDevice += controlPoint_OnAddedDevice;
                controlPoint.OnRemovedDevice += controlPoint_OnRemovedDevice;
                controlPoint.OnDeviceExpired += controlPoint_OnDeviceExpired;
                isConnected = true;
                controlPoint.StartDiscovery();
            }
            OnInterfaceModulesChanged(this.GetDomain());
            return true;

        }

        public void Disconnect()
        {
            /*
            if (localDevice != null)
            {
                localDevice.StopDevice();
                localDevice = null;
            }
            */
            if (controlPoint != null)
            {
                controlPoint.OnAddedDevice -= controlPoint_OnAddedDevice;
                controlPoint.OnRemovedDevice -= controlPoint_OnRemovedDevice;
                controlPoint.OnDeviceExpired -= controlPoint_OnDeviceExpired;
                var previous = controlPoint;
                controlPoint = null;
                previous.ShutDown();
            }
            isConnected = false;
        }

        public bool IsDevicePresent()
        {
            return true;
        }

        public object InterfaceControl(MigInterfaceCommand request)
        {
            return ExecuteCommand(request, GetUpnpDevice(request.Address));
        }

        internal object ExecuteCommand(MigInterfaceCommand request, UPnPDevice device)
        {
            if (device == null) return new ResponseStatus(Status.Error, "UPnP device unavailable");
            try
            {
                return Dispatch(request, device);
            }
            catch (TimeoutException) { return new ResponseStatus(Status.Error, "UPnP action timeout"); }
            catch (UPnPInvokeException ex)
            {
                return new ResponseStatus(Status.Error, ex.UPNP == null
                    ? "UPnP action unavailable" : "UPnP error " + ex.UPNP.ErrorCode);
            }
            catch (System.Net.Http.HttpRequestException) { return new ResponseStatus(Status.Error, "UPnP device unreachable"); }
            catch (NotSupportedException ex) { return new ResponseStatus(Status.Error, ex.Message); }
            catch (Exception ex)
            {
                return new ResponseStatus(Status.Error, "UPnP command failed: " + ex.GetType().Name);
            }
        }

        private object Dispatch(MigInterfaceCommand request, UPnPDevice device)
        {
            object returnValue = new ResponseStatus(Status.Ok);
            bool raiseEvent = false;
            string eventParameter = "Status.Unhandled";
            string eventValue = "";
            var name = request.Command.Replace(".", "_");
            if (!Enum.TryParse(name, out Commands command) || command.ToString() != name)
                return new ResponseStatus(Status.Error, "Unsupported UPnP command");

            // TODO: ??? Commands: SwitchPower, Dimming

            switch (command)
            {
            case Commands.Control_On:
            case Commands.Control_Off:
                {
                    bool commandValue = (command == Commands.Control_On ? true : false);
                    var newValue = new UPnPArgument("newTargetValue", commandValue);
                    var args = new[] {
                        newValue
                    };
                    InvokeUpnpDeviceService(device, "SwitchPower", "SetTarget", args);
                    //
                    raiseEvent = true;
                    eventParameter = "Status.Level";
                    eventValue = (commandValue ? "1" : "0");
                }
                break;
            case Commands.Control_Level:
                {
                    var newvalue = new UPnPArgument("NewLoadLevelTarget", (byte)uint.Parse(request.GetOption(0)));
                    var args = new[] {
                        newvalue
                    };
                    InvokeUpnpDeviceService(device, "Dimming", "SetLoadLevelTarget", args);
                    //
                    raiseEvent = true;
                    eventParameter = "Status.Level";
                    eventValue = (double.Parse(request.GetOption(0)) / 100d).ToString(CultureInfo.InvariantCulture);
                }
                break;
            default:
                return new ResponseStatus(Status.Error, "Unsupported UPnP command");
            case Commands.AvMedia_GetItem:
            case Commands.AvMedia_GetUri:
            case Commands.AvMedia_Browse:
            case Commands.AvMedia_BrowsePage:
            case Commands.AvMedia_GetSystemUpdateID:
                var directory = device?.Services?.Cast<UPnPService>().FirstOrDefault(s =>
                    s.ServiceID?.StartsWith("urn:upnp-org:serviceId:ContentDirectory", StringComparison.Ordinal) == true);
                if (directory == null)
                    return new ResponseStatus(Status.Error, "ContentDirectory unavailable");
                return ContentDirectory.Execute(command, request, (action, args) =>
                    directory.InvokeSync(action, args, 10000));
            case Commands.AvMedia_GetTransportInfo:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var transportState = new UPnPArgument("CurrentTransportState", "");
                    var transportStatus = new UPnPArgument("CurrentTransportStatus", "");
                    var currentSpeed = new UPnPArgument("CurrentSpeed", "");
                    var args = new[] {
                        instanceId,
                        transportState,
                        transportStatus,
                        currentSpeed
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "GetTransportInfo", args);
                    returnValue = Serialization.JsonSerialize(new
                    {
                        CurrentTransportState = transportState.DataValue?.ToString() ?? "",
                        CurrentTransportStatus = transportStatus.DataValue?.ToString() ?? "",
                        CurrentSpeed = currentSpeed.DataValue?.ToString() ?? ""
                    });
                }
                break;
            case Commands.AvMedia_GetMediaInfo:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var nrTracks = new UPnPArgument("NrTracks", (uint)0);
                    var mediaDuration = new UPnPArgument("MediaDuration", "");
                    var currentUri = new UPnPArgument("CurrentURI", "");
                    var currentUriMetadata = new UPnPArgument("CurrentURIMetaData", "");
                    var nextUri = new UPnPArgument("NextURI", "");
                    var nextUriMetadata = new UPnPArgument("NextURIMetaData", "");
                    var playMedium = new UPnPArgument("PlayMedium", "");
                    var recordMedium = new UPnPArgument("RecordMedium", "");
                    var writeStatus = new UPnPArgument("WriteStatus", "");
                    var args = new[] {
                        instanceId,
                        nrTracks,
                        mediaDuration,
                        currentUri,
                        currentUriMetadata,
                        nextUri,
                        nextUriMetadata,
                        playMedium,
                        recordMedium,
                        writeStatus
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "GetMediaInfo", args);
                    returnValue = Serialization.JsonSerialize(new
                    {
                        NrTracks = nrTracks.DataValue?.ToString() ?? "",
                        MediaDuration = mediaDuration.DataValue?.ToString() ?? "",
                        CurrentURI = currentUri.DataValue?.ToString() ?? "",
                        CurrentURIMetaData = GetJsonFromXmlItem(currentUriMetadata.DataValue?.ToString() ?? ""),
                        NextURI = nextUri.DataValue?.ToString() ?? "",
                        NextURIMetaData = GetJsonFromXmlItem(nextUriMetadata.DataValue?.ToString() ?? ""),
                        PlayMedium = playMedium.DataValue?.ToString() ?? "",
                        RecordMedium = recordMedium.DataValue?.ToString() ?? "",
                        WriteStatus = writeStatus.DataValue?.ToString() ?? ""
                    });
                }
                break;
            case Commands.AvMedia_GetPositionInfo:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var currentTrack = new UPnPArgument("Track", (uint)0);
                    var trackDuration = new UPnPArgument("TrackDuration", "");
                    var trackMetadata = new UPnPArgument("TrackMetaData", "");
                    var trackUri = new UPnPArgument("TrackURI", "");
                    var relativeTime = new UPnPArgument("RelTime", "");
                    var absoluteTime = new UPnPArgument("AbsTime", "");
                    var relativeCount = new UPnPArgument("RelCount", (uint)0);
                    var absoluteCount = new UPnPArgument("AbsCount", (uint)0);
                    var args = new[] {
                        instanceId,
                        currentTrack,
                        trackDuration,
                        trackMetadata,
                        trackUri,
                        relativeTime,
                        absoluteTime,
                        relativeCount,
                        absoluteCount
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "GetPositionInfo", args);
                    returnValue = Serialization.JsonSerialize(new
                    {
                        Track = currentTrack.DataValue?.ToString() ?? "",
                        TrackDuration = trackDuration.DataValue?.ToString() ?? "",
                        TrackMetaData = GetJsonFromXmlItem(trackMetadata.DataValue?.ToString() ?? ""),
                        TrackURI = trackUri.DataValue?.ToString() ?? "",
                        RelTime = relativeTime.DataValue?.ToString() ?? "",
                        AbsTime = absoluteTime.DataValue?.ToString() ?? "",
                        RelCount = relativeCount.DataValue?.ToString() ?? "",
                        AbsCount = absoluteCount.DataValue?.ToString() ?? ""
                    });
                }
                break;
            case Commands.AvMedia_SetUri:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var currentUri = new UPnPArgument("CurrentURI", request.GetOption(0));
                    var uriMetadata = new UPnPArgument("CurrentURIMetaData", request.GetOption(1));
                    var args = new[] {
                        instanceId,
                        currentUri,
                        uriMetadata
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "SetAVTransportURI", args);
                }
                break;
            case Commands.AvMedia_Play:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var speed = new UPnPArgument("Speed", "1");
                    var args = new[] {
                        instanceId,
                        speed
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "Play", args);
                }
                break;
            case Commands.AvMedia_Pause:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var args = new[] {
                        instanceId
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "Pause", args);
                }
                break;
            case Commands.AvMedia_Seek:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var unit = new UPnPArgument("Unit", "REL_TIME");
                    var target = new UPnPArgument("Target", request.GetOption(0));
                    var args = new[] {
                        instanceId,
                        unit,
                        target
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "Seek", args);
                }
                break;
            case Commands.AvMedia_Stop:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var args = new[] {
                        instanceId
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "Stop", args);
                }
                break;
            case Commands.AvMedia_Prev:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var args = new[] {
                        instanceId
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "Previous", args);
                }
                break;
            case Commands.AvMedia_Next:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var args = new[] {
                        instanceId
                    };
                    InvokeUpnpDeviceService(device, "AVTransport", "Next", args);
                }
                break;
            case Commands.AvMedia_GetMute:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var channel = new UPnPArgument("Channel", "Master");
                    var currentMute = new UPnPArgument("CurrentMute", "");
                    var args = new[] {
                        instanceId,
                        channel,
                        currentMute
                    };
                    InvokeUpnpDeviceService(device, "RenderingControl", "GetMute", args);
                    returnValue = new ResponseText(currentMute.DataValue.ToString());
                }
                break;
            case Commands.AvMedia_SetMute:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var channel = new UPnPArgument("Channel", "Master");
                    var mute = new UPnPArgument("DesiredMute", request.GetOption(0) == "1" ? true : false);
                    var args = new[] {
                        instanceId,
                        channel,
                        mute
                    };
                    InvokeUpnpDeviceService(device, "RenderingControl", "SetMute", args);
                }
                break;
            case Commands.AvMedia_GetVolume:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var channel = new UPnPArgument("Channel", "Master");
                    var currentVolume = new UPnPArgument("CurrentVolume", "");
                    var args = new[] {
                        instanceId,
                        channel,
                        currentVolume
                    };
                    InvokeUpnpDeviceService(device, "RenderingControl", "GetVolume", args);
                    returnValue = new ResponseText(currentVolume.DataValue.ToString());
                }
                break;
            case Commands.AvMedia_SetVolume:
                {
                    var instanceId = new UPnPArgument("InstanceID", (uint)0);
                    var channel = new UPnPArgument("Channel", "Master");
                    var volume = new UPnPArgument("DesiredVolume", UInt16.Parse(request.GetOption(0)));
                    var args = new[] {
                        instanceId,
                        channel,
                        volume
                    };
                    InvokeUpnpDeviceService(device, "RenderingControl", "SetVolume", args);
                }
                break;
            }

            // raise event
            if (raiseEvent)
            {
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + (device != null ? device.StandardDeviceType : "device"), eventParameter, eventValue);
            }

            return returnValue;
        }

        #endregion

        #region Public members

        public UPnP()
        {

        }

        public UpnpSmartControlPoint UpnpControlPoint
        {
            get { return controlPoint; }
        }

        /*
        public void CreateLocalDevice(
            string deviceGuid,
            string deviceType,
            string presentationUrl,
            string rootDirectory,
            string modelName,
            string modelDescription,
            string modelUrl,
            string modelNumber,
            string manufacturer,
            string manufacturerUrl
        )
        {
            if (localDevice != null)
            {
                localDevice.StopDevice();
                localDevice = null;
            }
            //
            IPHostEntry host;
            //string localIP = "";
            host = Dns.GetHostEntry(Dns.GetHostName());
            foreach (var ip in host.AddressList)
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork)
                {
                    //localIP = ip.ToString();
                    break;
                }
            }
            localDevice = UPnPDevice.CreateRootDevice(900, 1, rootDirectory);
            //hgdevice.Icon = null;
            if (presentationUrl != "")
            {
                localDevice.HasPresentation = true;
                localDevice.PresentationURL = presentationUrl;
            }
            localDevice.FriendlyName = modelName + ": " + Environment.MachineName;
            localDevice.Manufacturer = manufacturer;
            localDevice.ManufacturerURL = manufacturerUrl;
            localDevice.ModelName = modelName;
            localDevice.ModelDescription = modelDescription;
            if (Uri.IsWellFormedUriString(manufacturerUrl, UriKind.Absolute))
            {
                localDevice.ModelURL = new Uri(manufacturerUrl);
            }
            localDevice.ModelNumber = modelNumber;
            localDevice.StandardDeviceType = deviceType;
            localDevice.UniqueDeviceName = deviceGuid;
            localDevice.StartDevice();

        }
        */

        #endregion

        #region Private Members

        // Keep the legacy nested JSON string. Empty or vendor-specific metadata
        // must not discard an otherwise valid transport/position response.
        internal static string GetJsonFromXmlItem(string metadata)
        {
            if (string.IsNullOrWhiteSpace(metadata) || metadata == "NOT_IMPLEMENTED") return "";
            try
            {
                var item = XDocument.Parse(metadata).Descendants().FirstOrDefault(e => e.Name.LocalName == "item");
                return item == null ? "" : Serialization.JsonSerialize(item, true);
            }
            catch (XmlException) { return ""; }
        }

        private UPnPDevice GetUpnpDevice(string deviceId)
        {
            return controlPoint?.GetCurrentDevices().FirstOrDefault(d => d.UniqueDeviceName == deviceId);
        }

        private static void InvokeUpnpDeviceService(UPnPDevice device, string serviceId, string methodName, params UPnPArgument[] args)
        {
            var service = device.Services?.Cast<UPnPService>().FirstOrDefault(s =>
                s.ServiceID?.StartsWith("urn:upnp-org:serviceId:" + serviceId, StringComparison.Ordinal) == true);
            if (service == null) throw new NotSupportedException(serviceId + " unavailable");
            if (service.GetAction(methodName) == null)
                throw new NotSupportedException(serviceId + "." + methodName + " unavailable");
            service.InvokeSync(methodName, args, 10000);
        }

        private void controlPoint_OnAddedDevice(UpnpSmartControlPoint sender, UPnPDevice device)
        {
            lock (deviceOperationLock)
            {
                if (sender != controlPoint || !ReferenceEquals(GetUpnpDevice(device.UniqueDeviceName), device)) return;
                RegisterDevice(device);
            }
        }

        internal void RegisterDevice(UPnPDevice device)
        {
            lock (deviceOperationLock)
            {
                var address = device.UniqueDeviceName;
                var module = modules.Find(m => m.Address == address);
                bool isNew = module == null;
                if (isNew) module = new InterfaceModule { Domain = Domain, Address = address };
                var data = new UpnpModuleData { Holder = new DeviceHolder { Device = device } };
                switch (device.StandardDeviceType)
                {
                    case "MediaRenderer": data.Type = ModuleTypes.MediaReceiver; break;
                    case "MediaServer": data.Type = ModuleTypes.MediaTransmitter; break;
                    case "SwitchPower": data.Type = ModuleTypes.Switch; break;
                    case "BinaryLight": data.Type = ModuleTypes.Light; break;
                    case "DimmableLight": data.Type = ModuleTypes.Dimmer; break;
                    default: data.Type = ModuleTypes.Sensor; break;
                }
                lock (modules)
                {
                    module.Description = device.FriendlyName + " (" + device.ModelName + ")";
                    module.CustomData = data;
                    if (isNew) modules.Add(module);
                }

                // HomeGenie restores previously known modules during this synchronous refresh.
                OnInterfaceModulesChanged(Domain);
                OnInterfacePropertyChanged(Domain, "1", "DLNA/UPnP Controller", "Controller.Status", "Added node " + module.Description);
                OnInterfacePropertyChanged(Domain, address, "Node added " + device.FriendlyName, "UPnP.Status", "online");
                UpdateDeviceProperties(device);
                data.Holder.Initialized = true;
            }
        }

        private void controlPoint_OnRemovedDevice(UpnpSmartControlPoint sender, UPnPDevice device)
        {
            MarkUnavailable(device, false, sender);
        }

        private void controlPoint_OnDeviceExpired(UpnpSmartControlPoint sender, UPnPDevice device)
        {
            MarkUnavailable(device, true, sender);
        }

        internal void MarkUnavailable(UPnPDevice device, bool expired, UpnpSmartControlPoint sender = null)
        {
            lock (deviceOperationLock)
            {
                if (sender != null && sender != controlPoint) return;
                var module = modules.Find(m => m.Address == device.UniqueDeviceName);
                // A delayed byebye/expiry belongs to the old instance, even when UDNs match.
                if (module == null || !(module.CustomData is UpnpModuleData data) ||
                    !ReferenceEquals(data.Holder.Device, device)) return;
                OnInterfacePropertyChanged(Domain, "1", "DLNA/UPnP Controller", "Controller.Status",
                    (expired ? "Node expired " : "Removed node ") + module.Description);
                OnInterfacePropertyChanged(Domain, device.UniqueDeviceName,
                    (expired ? "Node expired " : "Node removed ") + device.FriendlyName,
                    "UPnP.Status", expired ? "expired" : "offline");
                OnInterfaceModulesChanged(Domain);
            }
        }

        //        private void _subscribe_sink(UPnPService sender, bool SubscribeOK)
        //        {
        //Console.WriteLine("\n\n\n" + sender.ServiceURN + "\n\n\n");
        //            if (SubscribeOK)
        //            {
        //                sender.OnUPnPEvent += sender_OnUPnPEvent;
        //            }
        //        }

        //        void sender_OnUPnPEvent(UPnPService sender, long SEQ)
        //        {
        //Console.WriteLine("\n\n\n" + sender.ServiceURN + " - " + SEQ + "\n\n\n");
        //        }

        private void UpdateDeviceProperties(UPnPDevice device)
        {
            if (String.IsNullOrWhiteSpace(device.StandardDeviceType)) return;
            OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.DeviceType", device.StandardDeviceType);
            OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.Version", device.Major + "." + device.Minor);
            // TODO: the following events are HG specific and should be moved somehow into HG code
            if (device.StandardDeviceType == "MediaRenderer")
            {
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "Widget.DisplayModule", "homegenie/generic/mediareceiver");
            }
            else if (device.StandardDeviceType == "MediaServer")
            {
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "Widget.DisplayModule", "homegenie/generic/mediaserver");
            }
            else if (device.HasPresentation && device.PresentationURL != null)
            {
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "Widget.DisplayModule", "homegenie/generic/link");
            }
            if (!String.IsNullOrWhiteSpace(device.DeviceURN))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.DeviceURN", device.DeviceURN);
            if (!String.IsNullOrWhiteSpace(device.DeviceURN_Prefix))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.DeviceURN_Prefix", device.DeviceURN_Prefix);
            if (!String.IsNullOrWhiteSpace(device.FriendlyName))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.FriendlyName", device.FriendlyName);
            if (!String.IsNullOrWhiteSpace(device.LocationURL))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.LocationURL", device.LocationURL);
            if (!String.IsNullOrWhiteSpace(device.ModelName))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.ModelName", device.ModelName);
            if (!String.IsNullOrWhiteSpace(device.ModelNumber))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.ModelNumber", device.ModelNumber);
            if (!String.IsNullOrWhiteSpace(device.ModelDescription))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.ModelDescription", device.ModelDescription);
            if (device.ModelURL != null)
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.ModelURL", device.ModelURL.ToString());
            if (!String.IsNullOrWhiteSpace(device.Manufacturer))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.Manufacturer", device.Manufacturer);
            if (!String.IsNullOrWhiteSpace(device.ManufacturerURL))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.ManufacturerURL", device.ManufacturerURL);
            if (!String.IsNullOrWhiteSpace(device.PresentationURL))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.PresentationURL", device.PresentationURL);
            if (!String.IsNullOrWhiteSpace(device.UniqueDeviceName))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.UniqueDeviceName", device.UniqueDeviceName);
            if (!String.IsNullOrWhiteSpace(device.SerialNumber))
                OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.SerialNumber", device.SerialNumber);
            OnInterfacePropertyChanged(this.GetDomain(), device.UniqueDeviceName, "UPnP " + device.FriendlyName, "UPnP.StandardDeviceType", device.StandardDeviceType);
        }


        #region Events

        protected virtual void OnInterfaceModulesChanged(string domain)
        {
            if (InterfaceModulesChanged != null)
            {
                var args = new InterfaceModulesChangedEventArgs(domain);
                InterfaceModulesChanged(this, args);
            }
        }

        protected virtual void OnInterfacePropertyChanged(string domain, string source, string description, string propertyPath, object propertyValue)
        {
            if (InterfacePropertyChanged != null)
            {
                var args = new InterfacePropertyChangedEventArgs(domain, source, description, propertyPath, propertyValue);
                InterfacePropertyChanged(this, args);
            }
        }

        #endregion

        #endregion

    }
    
    public class DeviceHolder
    {
        public UPnPDevice Device;
        public bool Initialized;
    }

    public class UpnpModuleData
    {
        public ModuleTypes Type = ModuleTypes.Generic;
        public DeviceHolder Holder;
    }

    #region UpnpSmartControlPoint helper class

    // adapted from:
    // https://code.google.com/p/phanfare-tools/
    // http://phanfare-tools.googlecode.com/svn/trunk/Phanfare.MediaServer/UPnP/Intel/UPNP/UPnPInternalSmartControlPoint.cs

    public sealed class UpnpSmartControlPoint
    {
        private ArrayList activeDeviceList = ArrayList.Synchronized(new ArrayList());
        private readonly Action<Discovery> startDiscovery;
        private readonly Action<UPnPDevice> releaseDevice;
        private bool stopped;
        private LifeTimeMonitor deviceLifeTimeClock = new LifeTimeMonitor();
        private Hashtable deviceTable = new Hashtable();
        private object deviceTableLock = new object();
        private LifeTimeMonitor deviceUpdateClock = new LifeTimeMonitor();
        private UPnPControlPoint genericControlPoint;
        private NetworkInfo hostNetworkInfo;
        private WeakEvent OnAddedDeviceEvent = new WeakEvent();
        private WeakEvent OnDeviceExpiredEvent = new WeakEvent();
        private WeakEvent OnRemovedDeviceEvent = new WeakEvent();
        private WeakEvent OnUpdatedDeviceEvent = new WeakEvent();
        private string searchFilter = "upnp:rootdevice";
        //"ssdp:all"; //

        public UpnpSmartControlPoint() : this(true) { }

        // Separate SSDP sockets from device initialization so both discovery paths
        // can also be exercised with a deterministic descriptor loader.
        internal UpnpSmartControlPoint(Action<Discovery> loader, Action<UPnPDevice> release = null)
        {
            startDiscovery = loader;
            releaseDevice = release ?? (device => device.Removed());
            deviceLifeTimeClock.OnExpired += DeviceLifeTimeClockSink;
            deviceUpdateClock.OnExpired += DeviceUpdateClockSink;
        }

        internal UpnpSmartControlPoint(bool startDiscovery) : this(attempt => attempt.Start())
        {
            hostNetworkInfo = new NetworkInfo(NetworkInfoNewInterfaceSink);
            hostNetworkInfo.OnInterfaceDisabled += NetworkInfoOldInterfaceSink;

            genericControlPoint = new UPnPControlPoint(hostNetworkInfo);
            genericControlPoint.OnSearch += UPnPControlPointSearchSink;
            genericControlPoint.OnNotify += SSDPNotifySink;
            if (startDiscovery) StartDiscovery();
        }

        internal void StartDiscovery()
        {
            FindDevices(searchFilter);
        }

        private void FindDevices(string filter)
        {
            // A network callback may already be queued when ShutDown unsubscribes.
            lock (deviceTableLock)
            {
                if (!stopped) genericControlPoint?.FindDeviceAsync(filter);
            }
        }

        public void ShutDown()
        {
            UPnPDevice[] devices;
            lock (deviceTableLock)
            {
                if (stopped) return;
                stopped = true;
                foreach (DeviceInfo info in deviceTable.Values) info.Pending?.Dispose();
                deviceLifeTimeClock.Clear();
                deviceUpdateClock.Clear();
                deviceTable.Clear();
                devices = GetCurrentDevices();
                activeDeviceList.Clear();
            }
            deviceLifeTimeClock.OnExpired -= DeviceLifeTimeClockSink;
            deviceUpdateClock.OnExpired -= DeviceUpdateClockSink;
            if (genericControlPoint != null)
            {
                hostNetworkInfo.OnNewInterface -= NetworkInfoNewInterfaceSink;
                hostNetworkInfo.OnInterfaceDisabled -= NetworkInfoOldInterfaceSink;
                genericControlPoint.OnSearch -= UPnPControlPointSearchSink;
                genericControlPoint.OnNotify -= SSDPNotifySink;
            }
            try
            {
                foreach (UPnPDevice dev in devices) releaseDevice(dev);
            }
            finally
            {
                hostNetworkInfo = null;
                genericControlPoint?.Dispose();
                genericControlPoint = null;
            }
        }

        public ArrayList DeviceTable
        {
            get { return activeDeviceList; }
        }

        public event DeviceHandler OnAddedDevice
        {
            add
            {
                OnAddedDeviceEvent.Register(value);
            }
            remove
            {
                OnAddedDeviceEvent.UnRegister(value);
            }
        }

        public event DeviceHandler OnDeviceExpired
        {
            add
            {
                OnDeviceExpiredEvent.Register(value);
            }
            remove
            {
                OnDeviceExpiredEvent.UnRegister(value);
            }
        }

        public event DeviceHandler OnRemovedDevice
        {
            add
            {
                OnRemovedDeviceEvent.Register(value);
            }
            remove
            {
                OnRemovedDeviceEvent.UnRegister(value);
            }
        }

        public event DeviceHandler OnUpdatedDevice
        {
            add
            {
                OnUpdatedDeviceEvent.Register(value);
            }
            remove
            {
                OnUpdatedDeviceEvent.UnRegister(value);
            }
        }

        // The factory can finish with the URL of any SCPD, including on failure.
        // Bind callbacks to this particular request, not just its UDN or URL.
        internal sealed class Discovery : IDisposable
        {
            private readonly UpnpSmartControlPoint owner;
            private readonly System.Threading.Timer deadline;
            internal readonly string Udn;
            internal readonly Uri Location;
            private readonly int maxAge;

            internal Discovery(UpnpSmartControlPoint owner, string udn, Uri location, int maxAge)
            {
                this.owner = owner;
                Udn = udn;
                Location = location;
                this.maxAge = maxAge;
                deadline = new System.Threading.Timer(_ => Expire(), null, 30000, -1);
            }

            internal void Start()
            {
                // Use the one-shot factory so an abandoned fetch is not retained
                // indefinitely by a shared factory's table of active requests.
                new UPnPDeviceFactory(Location, maxAge, Completed, Failed, IPAddress.Any, Udn);
            }

            internal void Completed(UPnPDeviceFactory sender, UPnPDevice device, Uri document)
            {
                owner.CompleteDiscovery(this, device);
            }

            internal void Failed(UPnPDeviceFactory sender, Uri document, Exception error, string udn)
            {
                if (udn == Udn) Expire();
            }

            internal void Expire() => owner.CompleteDiscovery(this, null);
            public void Dispose() => deadline.Dispose();
        }

        private void CompleteDiscovery(Discovery request, UPnPDevice device)
        {
            lock (deviceTableLock)
            {
                if (!(deviceTable[request.Udn] is DeviceInfo info) || info.Pending != request) return;
                request.Dispose();
                if (device == null || device.UniqueDeviceName != request.Udn ||
                    !Uri.TryCreate(device.LocationURL, UriKind.Absolute, out var descriptor) ||
                    descriptor != info.BaseURL)
                {
                    // A later search response or alive announcement can retry.
                    deviceTable.Remove(request.Udn);
                    return;
                }
                info.Pending = null;
                info.Device = device;
                deviceTable[request.Udn] = info;
                deviceLifeTimeClock.Add(request.Udn, info.MaxAge);
                activeDeviceList.Add(device);
            }
            OnAddedDeviceEvent.Fire(this, device);
        }

        private void DeviceLifeTimeClockSink(LifeTimeMonitor sender, object obj)
        {
            DeviceInfo info;
            lock (deviceTableLock)
            {
                if (!deviceTable.ContainsKey(obj))
                {
                    return;
                }
                info = (DeviceInfo)deviceTable[obj];
                if (info.Pending != null) return;
                deviceTable.Remove(obj);
                deviceUpdateClock.Remove(obj);
                if (activeDeviceList.Contains(info.Device))
                {
                    activeDeviceList.Remove(info.Device);
                }
                else
                {
                    info.Device = null;
                }
            }
            if (info.Device != null)
            {
                releaseDevice(info.Device);
                OnDeviceExpiredEvent.Fire(this, info.Device);
            }
        }

        private void DeviceUpdateClockSink(LifeTimeMonitor sender, object obj)
        {
            lock (deviceTableLock)
            {
                if (deviceTable.ContainsKey(obj))
                {
                    DeviceInfo info = (DeviceInfo)deviceTable[obj];
                    if (info.Device != null && info.PendingBaseURL != null)
                    {
                        info.BaseURL = info.PendingBaseURL;
                        info.PendingBaseURL = null;
                        info.MaxAge = info.PendingMaxAge;
                        info.SourceEP = info.PendingSourceEP;
                        info.LocalEP = info.PendingLocalEP;
                        info.NotifyTime = DateTime.Now;
                        info.Device.UpdateDevice(info.BaseURL, info.LocalEP.Address);
                        deviceTable[obj] = info;
                        deviceLifeTimeClock.Add(info.UDN, info.MaxAge);
                    }
                }
            }
        }

        public UPnPDevice[] GetCurrentDevices()
        {
            return (UPnPDevice[])activeDeviceList.ToArray(typeof(UPnPDevice));
        }

        private void NetworkInfoNewInterfaceSink(NetworkInfo sender, IPAddress Intfce)
        {
            StartDiscovery();
        }

        private void NetworkInfoOldInterfaceSink(NetworkInfo sender, IPAddress Intfce)
        {
            ArrayList list = new ArrayList();
            lock (deviceTableLock)
            {
                if (stopped) return;
                foreach (UPnPDevice device in GetCurrentDevices())
                {
                    if (Intfce.Equals(device.InterfaceToHost))
                    {
                        list.Add(UnprotectedRemoveMe(device));
                    }
                }
            }
            foreach (UPnPDevice device2 in list)
            {
                if (device2 == null) continue;
                OnRemovedDeviceEvent.Fire(this, device2);
                releaseDevice(device2);
            }
            StartDiscovery();
        }

        internal void RemoveMe(UPnPDevice _d)
        {
            UPnPDevice parentDevice = _d;
            UPnPDevice device2 = null;
            while (parentDevice.ParentDevice != null)
            {
                parentDevice = parentDevice.ParentDevice;
            }
            lock (deviceTableLock)
            {
                if (!deviceTable.ContainsKey(parentDevice.UniqueDeviceName))
                {
                    return;
                }
                device2 = UnprotectedRemoveMe(parentDevice);
            }
            if (device2 != null)
            {
                releaseDevice(device2);
            }
            if (device2 != null)
            {
                OnRemovedDeviceEvent.Fire(this, device2);
            }
        }

        public void Rescan(string filter = null)
        {
            lock (this.deviceTableLock)
            {
                IDictionaryEnumerator enumerator = deviceTable.GetEnumerator();
                while (enumerator.MoveNext())
                {
                    string key = (string)enumerator.Key;
                    if (((DeviceInfo)enumerator.Value).Device != null) deviceLifeTimeClock.Add(key, 20);
                }
            }
            FindDevices(filter ?? searchFilter);
        }

        internal void SSDPNotifySink(IPEndPoint source, IPEndPoint local, Uri LocationURL, bool IsAlive, string USN, string SearchTarget, int MaxAge, HTTPMessage Packet)
        {
            UPnPDevice device = null;
            if (SearchTarget == searchFilter)
            {
                if (!IsAlive)
                {
                    lock (deviceTableLock)
                    {
                        device = UnprotectedRemoveMe(USN);
                    }
                    if (device != null)
                    {
                        releaseDevice(device);
                    }
                    if (device != null)
                    {
                        OnRemovedDeviceEvent.Fire(this, device);
                    }
                }
                else
                {
                    UPnPControlPointSearchSink(source, local, LocationURL, USN, SearchTarget, MaxAge);
                }
            }
        }

        internal UPnPDevice UnprotectedRemoveMe(UPnPDevice _d)
        {
            UPnPDevice parentDevice = _d;
            while (parentDevice.ParentDevice != null)
            {
                parentDevice = parentDevice.ParentDevice;
            }
            if (!(deviceTable[parentDevice.UniqueDeviceName] is DeviceInfo info) ||
                !ReferenceEquals(info.Device, parentDevice)) return null;
            return UnprotectedRemoveMe(parentDevice.UniqueDeviceName);
        }

        internal UPnPDevice UnprotectedRemoveMe(string UDN)
        {
            UPnPDevice device = null;
            try
            {
                DeviceInfo info = (DeviceInfo)deviceTable[UDN];
                info.Pending?.Dispose();
                device = info.Device;
                deviceTable.Remove(UDN);
                deviceLifeTimeClock.Remove(info.UDN);
                deviceUpdateClock.Remove(info.UDN);
                activeDeviceList.Remove(device);
            }
            catch
            {
            }
            return device;
        }

        internal void UPnPControlPointSearchSink(IPEndPoint source, IPEndPoint local, Uri LocationURL, string USN, string SearchTarget, int MaxAge)
        {
            if (string.IsNullOrEmpty(USN) || LocationURL == null || !LocationURL.IsAbsoluteUri) return;
            Discovery request;
            lock (deviceTableLock)
            {
                if (stopped) return;
                if (deviceTable[USN] is DeviceInfo current)
                {
                    if (current.Device != null)
                    {
                        if (current.BaseURL == LocationURL)
                        {
                            deviceUpdateClock.Remove(USN);
                            current.PendingBaseURL = null;
                            current.PendingLocalEP = current.PendingSourceEP = null;
                            current.NotifyTime = DateTime.Now;
                            current.MaxAge = MaxAge;
                            deviceTable[USN] = current;
                            deviceLifeTimeClock.Add(USN, MaxAge);
                        }
                        else if (current.NotifyTime.AddSeconds(10) < DateTime.Now)
                        {
                            current.PendingBaseURL = LocationURL;
                            current.PendingMaxAge = MaxAge;
                            current.PendingLocalEP = local;
                            current.PendingSourceEP = source;
                            deviceTable[USN] = current;
                            deviceUpdateClock.Add(USN, 3);
                        }
                        return;
                    }
                    // Duplicate SSDP traffic must not extend the initialization deadline.
                    if (current.BaseURL == LocationURL) return;
                    current.Pending?.Dispose();
                }

                request = new Discovery(this, USN, LocationURL, MaxAge);
                deviceTable[USN] = new DeviceInfo
                {
                    UDN = USN, BaseURL = LocationURL, NotifyTime = DateTime.Now,
                    MaxAge = MaxAge, LocalEP = local, SourceEP = source, Pending = request
                };
            }

            try { startDiscovery(request); }
            catch (Exception ex)
            {
                request.Expire();
                EventLogger.Log(this, EventLogEntryType.Error, "UPnP discovery failed: " + ex.GetType().Name);
            }
        }

        public delegate void DeviceHandler(UpnpSmartControlPoint sender, UPnPDevice Device);

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInfo
        {
            public Discovery Pending;
            public UPnPDevice Device;
            public DateTime NotifyTime;
            public string UDN;
            public Uri BaseURL;
            public int MaxAge;
            public IPEndPoint LocalEP;
            public IPEndPoint SourceEP;
            public Uri PendingBaseURL;
            public int PendingMaxAge;
            public IPEndPoint PendingLocalEP;
            public IPEndPoint PendingSourceEP;
        }
    }

    #endregion

}
