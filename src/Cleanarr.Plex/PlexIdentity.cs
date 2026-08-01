namespace Cleanarr.Plex;

public sealed class PlexIdentity
{
    internal PlexIdentity(int size, bool claimed, string machineIdentifier, string version)
    {
        Size = size;
        Claimed = claimed;
        MachineIdentifier = machineIdentifier;
        Version = version;
    }

    public int Size { get; }

    public bool Claimed { get; }

    public string MachineIdentifier { get; }

    public string Version { get; }
}
