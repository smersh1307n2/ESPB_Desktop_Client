namespace Espb.ControlClient.Protocol;

public static class EspbCtlConstants
{
    public const byte Magic0 = 0x45; // 'E'
    public const byte Magic1 = 0x43; // 'C'
    public const byte ProtocolVersion = 1;
    public const int HeaderSize = 10;
    public const int CrcSize = 4;
    public const int FrameOverhead = HeaderSize + CrcSize; // 14 B
    public const int ManifestEntryWireSize = 100;
    public const int SpaceInfoWireSize = 28;
    public const int CapsWireSize = 100;
    public const int StatusWireSize = 72;
    public const int ListItemWireSize = 48;
    public const int MaxDeps = 4;
    public const int NameLen = 32;
    public const int MaxArgs = 8;
}

public enum EspbCtlFrameType : byte
{
    Request = 1,
    Response = 2,
    Event = 3,
}

public enum EspbCtlCmd : byte
{
    Ping = 0x01,
    Caps = 0x02,
    Status = 0x03,
    List = 0x04,

    UploadBegin = 0x10,
    UploadChunk = 0x11,
    UploadCommit = 0x12,
    UploadAbort = 0x13,

    RamBegin = 0x20,
    RamChunk = 0x21,
    RamCommitRun = 0x22,
    RamAbort = 0x23,

    Upsert = 0x30,
    SetFlags = 0x31,
    Remove = 0x32,

    Start = 0x40,
    Stop = 0x41,
    StopAll = 0x42,
    Switch = 0x43,
    ActivateSet = 0x44,
    RunSequence = 0x45,
    CallExport = 0x46,
    Reboot = 0x47,
}

public enum EspbCtlStatus : byte
{
    Ok = 0x00,
    Invalid = 0x01,
    Unsupported = 0x02,
    Unauthorized = 0x03,
    NotFound = 0x04,
    BusyRefcount = 0x05,
    BusyState = 0x06,
    NoSpace = 0x07,
    NoMem = 0x08,
    Crc = 0x09,
    BadMagic = 0x0A,
    Runtime = 0x0B,
    Overflow = 0x0C,
    RollbackFailed = 0x0D,
}

public enum EspbCtlSessionState : byte
{
    Idle = 0,
    FlashUpload = 1,
    RamUpload = 2,
}

public enum EspbCtlArgType : byte
{
    I32 = 1,
    I64 = 2,
    U32 = 3,
    U64 = 4,
    F32 = 5,
    F64 = 6,
}

public enum EspbModuleRole : byte
{
    Oneshot = 0,
    Resident = 1,
}

public enum EspbExecPolicy : byte
{
    Auto = 0,
    Interp = 1,
    Jit = 2,
    AotXipOnly = 3,
    AotForceRecompile = 4,
}

public enum EspbSourceMode : byte
{
    MmapZeroCopy = 0,
    RamCopy = 1,
}

[Flags]
public enum EspbEntryFlags : byte
{
    None = 0,
    Enabled = 1 << 0,
    AutoStart = 1 << 1,
    Quarantine = 1 << 2,
}

[Flags]
public enum EspbTransitionFlags : uint
{
    None = 0,
    Persist = 1u << 0,
    Rollback = 1u << 1,
    Cascade = 1u << 2,
    StopOthers = 1u << 3,
}

[Flags]
public enum EspbRemoveFlags : byte
{
    None = 0,
    AotCache = 1 << 0,
    Cascade = 1 << 1,
}

[Flags]
public enum EspbExecCaps : uint
{
    None = 0,
    Interp = 1u << 0,
    Jit = 1u << 1,
    AotXip = 1u << 2,
    AotCompile = 1u << 3,
}

[Flags]
public enum EspbSrcCaps : uint
{
    None = 0,
    FlashMmap = 1u << 0,
    FlashRam = 1u << 1,
    RamEphem = 1u << 2,
    AotFromRam = 1u << 3,
}

[Flags]
public enum EspbFeatCaps : uint
{
    None = 0,
    Contracts = 1u << 0,
    ContractHost = 1u << 1,
    Quarantine = 1u << 2,
    AsyncQueue = 1u << 3,
    CtlProtocol = 1u << 4,
}

[Flags]
public enum EspbModulePresence : byte
{
    None = 0,
    InSrcStore = 1 << 0,
    InManifest = 1 << 1,
    IsActive = 1 << 2,
    IsEphemeral = 1 << 3,
    HasAotCache = 1 << 4,
}
