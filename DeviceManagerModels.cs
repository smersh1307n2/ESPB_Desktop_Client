using System.Globalization;
using System.Text;
using Espb.ControlClient.Protocol;

namespace ESPB_Desktop_Client;

public sealed class ModuleRowViewModel
{
    public EspbModuleStatus Status { get; }

    public ModuleRowViewModel(EspbModuleStatus status)
    {
        Status = status;
    }

    public uint ModuleId => Status.ModuleId;
    public string ModuleIdHex => $"0x{Status.ModuleId:X8}";
    public uint Version => Status.ModuleVersion;
    public uint SourceSize => Status.SourceSize;
    public string CrcHex => $"0x{Status.SourceCrc32:X8}";
    public ushort Order => Status.Order;
    public string Role => Status.Role.ToString();
    public string ExecPolicy => Status.ExecPolicy.ToString();
    public string SourceMode => Status.SourceMode.ToString();
    public string Flags => Status.Flags == EspbEntryFlags.None ? "-" : Status.Flags.ToString();
    public string Presence => FormatPresence(Status.PresenceFlags);
    public string ActiveState => Status.PresenceFlags.HasFlag(EspbModulePresence.IsActive)
        ? ActiveKindName(Status.ActiveKind)
        : "-";
    public uint RefCount => Status.ActiveRefcount;
    public string BootInfo => $"{Status.BootAttempts}/{Status.MaxBootAttempts}";
    public string DependsOnText
    {
        get
        {
            var nonZero = Status.DependsOn.Where(id => id != 0).Select(id => $"0x{id:X}").ToArray();
            return nonZero.Length == 0 ? "-" : string.Join(", ", nonZero);
        }
    }

    private static string ActiveKindName(byte kind) => kind switch
    {
        1 => "INTERP",
        2 => "JIT",
        3 => "AOT",
        _ => $"#{kind}"
    };

    private static string FormatPresence(EspbModulePresence flags)
    {
        var parts = new List<string>(5);
        if (flags.HasFlag(EspbModulePresence.InSrcStore)) parts.Add("SRC");
        if (flags.HasFlag(EspbModulePresence.InManifest)) parts.Add("MNF");
        if (flags.HasFlag(EspbModulePresence.IsActive)) parts.Add("ACT");
        if (flags.HasFlag(EspbModulePresence.IsEphemeral)) parts.Add("RAM");
        if (flags.HasFlag(EspbModulePresence.HasAotCache)) parts.Add("AOT");
        return parts.Count == 0 ? "-" : string.Join("|", parts);
    }
}

internal static class DeviceManagerParsers
{
    public static bool TryParseUInt32(string? raw, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(s.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value);
        }
        return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public static uint[] ParseIdList(string? raw, int maxCount, string fieldName)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<uint>();
        }
        string[] tokens = raw.Split(new[] { ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > maxCount)
        {
            throw new FormatException($"{fieldName} supports at most {maxCount} module IDs.");
        }
        var ids = new uint[tokens.Length];
        for (int i = 0; i < tokens.Length; i++)
        {
            if (!TryParseUInt32(tokens[i], out uint id))
            {
                throw new FormatException($"Invalid module ID '{tokens[i]}' in {fieldName}. Use hex (0x2101) or decimal.");
            }
            ids[i] = id;
        }
        return ids;
    }

    public static IReadOnlyList<EspbCtlArg> ParseArgs(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Array.Empty<EspbCtlArg>();
        }
        string[] tokens = raw.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length > EspbCtlConstants.MaxArgs)
        {
            throw new FormatException($"At most {EspbCtlConstants.MaxArgs} arguments are supported.");
        }
        var args = new List<EspbCtlArg>(tokens.Length);
        foreach (string rawTok in tokens)
        {
            string tok = rawTok.Trim();
            if (tok.Length == 0) continue;

            string typePart = "i32";
            string valPart = tok;
            int colon = tok.IndexOf(':');
            if (colon >= 0)
            {
                typePart = tok.Substring(0, colon).Trim().ToLowerInvariant();
                valPart = tok.Substring(colon + 1).Trim();
            }

            switch (typePart)
            {
                case "i32":
                    if (valPart.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                        uint.TryParse(valPart.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hx32))
                    {
                        args.Add(EspbCtlArg.FromI32(unchecked((int)hx32)));
                    }
                    else if (int.TryParse(valPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out int i32))
                    {
                        args.Add(EspbCtlArg.FromI32(i32));
                    }
                    else
                    {
                        throw new FormatException($"Invalid i32 argument '{tok}'.");
                    }
                    break;
                case "u32":
                    if (!TryParseUInt32(valPart, out uint u32))
                        throw new FormatException($"Invalid u32 argument '{tok}'.");
                    args.Add(EspbCtlArg.FromU32(u32));
                    break;
                case "i64":
                    if (long.TryParse(valPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out long i64))
                    {
                        args.Add(EspbCtlArg.FromI64(i64));
                    }
                    else
                    {
                        throw new FormatException($"Invalid i64 argument '{tok}'.");
                    }
                    break;
                case "u64":
                    if (valPart.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                        ulong.TryParse(valPart.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out ulong h64))
                    {
                        args.Add(EspbCtlArg.FromU64(h64));
                    }
                    else if (ulong.TryParse(valPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong u64))
                    {
                        args.Add(EspbCtlArg.FromU64(u64));
                    }
                    else
                    {
                        throw new FormatException($"Invalid u64 argument '{tok}'.");
                    }
                    break;
                case "f32":
                    if (!float.TryParse(valPart, NumberStyles.Float, CultureInfo.InvariantCulture, out float f32))
                        throw new FormatException($"Invalid f32 argument '{tok}'.");
                    args.Add(EspbCtlArg.FromF32(f32));
                    break;
                case "f64":
                    if (!double.TryParse(valPart, NumberStyles.Float, CultureInfo.InvariantCulture, out double f64))
                        throw new FormatException($"Invalid f64 argument '{tok}'.");
                    args.Add(EspbCtlArg.FromF64(f64));
                    break;
                default:
                    throw new FormatException($"Unsupported arg type '{typePart}'. Use i32, u32, i64, u64, f32, or f64.");
            }
        }
        return args;
    }

    public static string FormatBytes(uint bytes)
    {
        if (bytes >= 1024u * 1024u)
            return $"{bytes / (1024.0 * 1024.0):F2} MiB";
        if (bytes >= 1024u)
            return $"{bytes / 1024.0:F1} KiB";
        return $"{bytes} B";
    }

    public static string FormatReturnValue(ulong raw)
    {
        int i32 = unchecked((int)(raw & 0xFFFFFFFFUL));
        long i64 = unchecked((long)raw);
        return $"u64={raw} | i32={i32} | i64={i64} | hex=0x{raw:X}";
    }

    public static string FormatCapabilities(EspbCapabilities caps)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Exec Caps:          {caps.ExecCaps}");
        sb.AppendLine($"Source Caps:        {caps.SrcCaps}");
        sb.AppendLine($"Feature Caps:       {caps.FeatCaps}");
        sb.AppendLine($"Max Manifest:       {caps.MaxManifestEntries}");
        sb.AppendLine($"Max Active Slots:   {caps.MaxActiveSlots}");
        sb.AppendLine($"Max Dependencies:   {caps.MaxDeps}");
        sb.AppendLine($"Max Chunk Size:     {caps.MaxChunkSize} B");
        sb.AppendLine($"Max RAM Module:     {FormatBytes(caps.MaxRamModuleSize)} ({caps.MaxRamModuleSize} B)");
        sb.AppendLine($"AOT Layout Hash:    0x{caps.AotLayoutHash:X8}");
        sb.AppendLine($"Active Slots:       {caps.ActiveCount}");
        sb.AppendLine($"Free Heap:          {FormatBytes(caps.FreeHeapBytes)} ({caps.FreeHeapBytes} B)");
        sb.AppendLine();
        sb.AppendLine("SRC Partition:");
        AppendSpace(sb, caps.SrcSpace);
        sb.AppendLine();
        sb.AppendLine("AOT Partition:");
        AppendSpace(sb, caps.AotSpace);
        return sb.ToString();
    }

    private static void AppendSpace(StringBuilder sb, EspbSpaceInfo space)
    {
        sb.AppendLine($"  Partition Size:   {FormatBytes(space.PartitionSize)} ({space.PartitionSize} B)");
        sb.AppendLine($"  Pool Size:        {FormatBytes(space.PoolSize)} ({space.PoolSize} B)");
        sb.AppendLine($"  Used / Free:      {FormatBytes(space.UsedBytes)} / {FormatBytes(space.FreeBytes)}");
        sb.AppendLine($"  Largest Free:     {FormatBytes(space.LargestFreeBlock)}");
        sb.AppendLine($"  Largest Unmapped: {FormatBytes(space.LargestUnmappedBlock)}");
        sb.AppendLine($"  Active MMU Maps:  {space.ActiveMapCount}");
    }
}
