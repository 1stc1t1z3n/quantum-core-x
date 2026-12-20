using System.Collections.Frozen;

namespace QuantumCore.Networking;

/// <summary>
/// SEC-04: client packets of the original protocol that we do not define yet, with their fixed size in bytes
/// (header and trailing sequence byte included). The server skips them, so a client using a feature we do not
/// have stays connected. Sizes from the original packet table (packed structs, ENABLE_CHEQUE_SYSTEM on). Remove
/// an entry when its packet is defined. Variable-size packets (text 0x40, messenger 0x43, own shop 0x37, guild
/// symbol upload 0x70) and unknown sub headers of a defined header still close the connection.
/// </summary>
public static class OriginalClientPackets
{
    public static readonly FrozenDictionary<byte, int> Sizes = new Dictionary<byte, int>
    {
        [0x01] = 50, // login
        [0x0C] = 13, // item drop
        [0x1B] = 11, // exchange
        [0x1E] = 67, // quest input string
        [0x1F] = 7, // quest confirm
        [0x41] = 2, // warp
        [0x45] = 6, // mall checkout
        [0x46] = 6, // safebox checkin
        [0x47] = 6, // safebox checkout
        [0x4B] = 8, // party set state
        [0x4C] = 7, // party use skill
        [0x4D] = 9, // safebox item move
        [0x51] = 15, // answer make guild
        [0x52] = 3, // fishing
        [0x60] = 4, // refine
        [0x64] = 9, // mark login (no sequence)
        [0x65] = 322, // mark crc list (no sequence)
        [0x66] = 773, // mark upload (no sequence)
        [0x68] = 1, // mark index list (no sequence)
        [0x6A] = 28, // change name
        [0x6F] = 66, // login3 (defined on the auth server only)
        [0x71] = 13, // symbol crc (no sequence)
        [0x72] = 6, // script select item
        [0x74] = 51, // login5 openid
        [0xCA] = 11, // passpod answer
        [0xCD] = 47, // dragon soul refine (no sequence)
        [0xD8] = 65, // private shop search
        [0xD9] = 2, // private shop search close
        [0xDA] = 7, // private shop search buy item
        [0xFB] = 261, // key agreement (no sequence)
        [0xFC] = 14, // time sync
        [0xFD] = 68, // client version
    }.ToFrozenDictionary();
}
