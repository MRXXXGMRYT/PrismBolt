namespace PrismBolt.Core.AdBlock;

/// <summary>Resource contexts that filters can target ($script, $image, ...).</summary>
public enum AdBlockResourceType
{
    Other,
    Document,
    Subdocument,
    Stylesheet,
    Script,
    Image,
    Font,
    Media,
    Xhr,
    Websocket,
    Ping,
}
