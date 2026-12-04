using System;
using Unity.Netcode;
using UnityEngine;

//Snapshot of a rat replicated to every client through RatManager's NetworkList
public struct RatData : INetworkSerializable, IEquatable<RatData>
{
    public ushort id;
    public Vector3 position;
    public byte healthPercent;
    public bool slowed;
    public bool attacking;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref id);
        serializer.SerializeValue(ref position);
        serializer.SerializeValue(ref healthPercent);
        serializer.SerializeValue(ref slowed);
        serializer.SerializeValue(ref attacking);
    }

    public bool Equals(RatData other)
    {
        return id == other.id && position == other.position && healthPercent == other.healthPercent
            && slowed == other.slowed && attacking == other.attacking;
    }
}

public struct TrapData : INetworkSerializable, IEquatable<TrapData>
{
    public ushort id;
    public Vector3 position;
    public byte type; //TrapType

    public TrapType Type => (TrapType)type;

    public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
    {
        serializer.SerializeValue(ref id);
        serializer.SerializeValue(ref position);
        serializer.SerializeValue(ref type);
    }

    public bool Equals(TrapData other)
    {
        return id == other.id && position == other.position && type == other.type;
    }
}
