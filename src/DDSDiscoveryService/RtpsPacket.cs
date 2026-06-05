namespace DDSDiscoveryService;

public static class RtpsPacket
{
    private static ReadOnlySpan<byte> Magic => "RTPS"u8;

    public static bool HasRtpsMagic(ReadOnlySpan<byte> payload)
        => payload.Length >= Magic.Length && payload[..Magic.Length].SequenceEqual(Magic);
}
