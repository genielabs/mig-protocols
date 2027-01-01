using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using System.Xml.Linq;
using MIG.Utility;
using OpenSource.UPnP;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("MIG.Protocols.Tests")]

namespace MIG.Interfaces.Protocols
{
    internal static class ContentDirectory
    {
        private const string Filter = "upnp:album,upnp:artist,upnp:genre,upnp:title,res@size,res@duration,res@bitrate,res@sampleFrequency,res@bitsPerSample,res@nrAudioChannels,res@protocolInfo,res@protection,res@importUri";

        private static bool UInt(string value, out uint number) =>
            uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);

        private static uint Counter(UPnPArgument argument)
        {
            if (!UInt(Convert.ToString(argument.DataValue, CultureInfo.InvariantCulture), out var value))
                throw new FormatException();
            return value;
        }

        internal static object Execute(UPnP.Commands command, MigInterfaceCommand request,
            Action<string, UPnPArgument[]> invoke)
        {
            try
            {
                if (command == UPnP.Commands.AvMedia_GetSystemUpdateID)
                {
                    var id = new UPnPArgument("Id", "");
                    invoke("GetSystemUpdateID", new[] { id });
                    return Serialization.JsonSerialize(new { SystemUpdateID = Counter(id) });
                }

                bool page = command == UPnP.Commands.AvMedia_BrowsePage;
                bool metadata = command == UPnP.Commands.AvMedia_GetItem || command == UPnP.Commands.AvMedia_GetUri;
                uint start = 0, count = metadata ? 1u : 0u;
                string objectId = request.GetOption(0);
                if (page && (string.IsNullOrEmpty(objectId) || !UInt(request.GetOption(1), out start)
                    || !UInt(request.GetOption(2), out count) || count == 0))
                    return new ResponseStatus(Status.Error, "Expected object ID, starting index and positive count");

                var result = new UPnPArgument("Result", "");
                var returned = new UPnPArgument("NumberReturned", "");
                var total = new UPnPArgument("TotalMatches", "");
                var update = new UPnPArgument("UpdateID", "");
                invoke("Browse", new[] {
                    new UPnPArgument("ObjectID", objectId),
                    new UPnPArgument("BrowseFlag", metadata ? "BrowseMetadata" : "BrowseDirectChildren"),
                    new UPnPArgument("Filter", Filter),
                    new UPnPArgument("StartingIndex", start),
                    new UPnPArgument("RequestedCount", count),
                    new UPnPArgument("SortCriteria", ""),
                    result, returned, total, update
                });

                var xml = Convert.ToString(result.DataValue);
                if (string.IsNullOrWhiteSpace(xml)) throw new FormatException();
                var root = XDocument.Parse(xml).Root;
                if (root == null || root.Name.LocalName != "DIDL-Lite") throw new FormatException();
                if (metadata)
                {
                    var item = root.Elements().FirstOrDefault(x => x.Name.LocalName == "item");
                    if (item == null) return new ResponseStatus(Status.Error, "Media item not found");
                    if (command == UPnP.Commands.AvMedia_GetItem) return Serialization.JsonSerialize(item, true);
                    var resource = item.Elements().FirstOrDefault(x => x.Attribute("protocolInfo") != null);
                    if (resource == null) return new ResponseStatus(Status.Error, "Media resource not found");
                    return new ResponseText(resource.Value);
                }

                var items = new List<object>();
                foreach (var row in root.Elements())
                {
                    string id = (string)row.Attribute("id");
                    string title = row.Elements().FirstOrDefault(x => x.Name.LocalName == "title")?.Value;
                    string type = row.Elements().FirstOrDefault(x => x.Name.LocalName == "class")?.Value;
                    if (string.IsNullOrEmpty(id) || title == null || string.IsNullOrEmpty(type)) throw new FormatException();
                    var resource = row.Elements().FirstOrDefault(x => x.Name.LocalName == "res");
                    if (resource != null && (type.StartsWith("object.item.videoItem", StringComparison.Ordinal)
                        || type.StartsWith("object.item.audioItem", StringComparison.Ordinal)
                        || type.StartsWith("object.item.imageItem", StringComparison.Ordinal)))
                        items.Add(new { Id = id, Title = title, Class = type, ProtocolInfo = (string)resource.Attribute("protocolInfo") ?? "" });
                    else
                        items.Add(new { Id = id, Title = title, Class = type });
                }

                if (!page) return Serialization.JsonSerialize(items);
                uint number = Counter(returned), matches = Counter(total);
                if (number != items.Count || number > count || (number == 0 && start < matches)
                    || (matches > 0 && number > 0 && (ulong)start + number > matches))
                    return new ResponseStatus(Status.Error, "Inconsistent ContentDirectory page");
                return Serialization.JsonSerialize(new {
                    NumberReturned = number, TotalMatches = matches, UpdateID = Counter(update), Items = items
                });
            }
            catch (TimeoutException) { return new ResponseStatus(Status.Error, "ContentDirectory timeout"); }
            catch (UPnPInvokeException ex)
            {
                return new ResponseStatus(Status.Error, ex.UPNP == null
                    ? "ContentDirectory action unavailable" : "UPnP error " + ex.UPNP.ErrorCode);
            }
            catch (System.Net.Http.HttpRequestException) { return new ResponseStatus(Status.Error, "Media server unreachable"); }
            catch (XmlException) { return new ResponseStatus(Status.Error, "Invalid ContentDirectory XML"); }
            catch (FormatException) { return new ResponseStatus(Status.Error, "Invalid ContentDirectory response"); }
            catch (Exception ex) { return new ResponseStatus(Status.Error, "ContentDirectory failure: " + ex.GetType().Name); }
        }
    }
}
