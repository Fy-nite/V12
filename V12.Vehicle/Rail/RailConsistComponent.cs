using System.Collections.Generic;
using MongoDB.Bson.Serialization.Attributes;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Vehicle.Rail;

/// <summary>
/// Optional grouping for a set of coupled rail carriers: a train consist, a
/// tram, a coaster train. It owns no physics; it gives game code one handle for
/// the whole rake (speed from the lead car, derail state, re-railing everyone).
/// </summary>
[ComponentEntry("PHYSICS", "Rail Consist", SortOrder = 25, Icon = "train-front")]
public sealed class RailConsistComponent : ComponentBase
{
    public override string Name => "Rail Consist";
    public override string Description => "Groups coupled rail carriers for telemetry and re-railing";

    private readonly List<RailCarrierComponent> _members = new();

    /// <summary>Carriers in this consist, lead car first.</summary>
    [BsonIgnore]
    public IReadOnlyList<RailCarrierComponent> Members => _members;

    [BsonIgnore]
    public RailCarrierComponent? Lead => _members.Count > 0 ? _members[0] : null;

    [BsonIgnore]
    public int CarCount => _members.Count;

    [BsonIgnore]
    public bool IsAnyDerailed
    {
        get
        {
            for (int i = 0; i < _members.Count; i++)
                if (_members[i].IsDerailed)
                    return true;
            return false;
        }
    }

    [BsonIgnore]
    public int DerailCount
    {
        get
        {
            int count = 0;
            for (int i = 0; i < _members.Count; i++)
                if (_members[i].IsDerailed)
                    count++;
            return count;
        }
    }

    /// <summary>Signed speed of the lead car along the track, m/s.</summary>
    [BsonIgnore]
    public float ForwardSpeed => Lead?.ForwardSpeed ?? 0f;

    [BsonIgnore]
    public float SpeedKph => Lead?.SpeedKph ?? 0f;

    public void AddMember(RailCarrierComponent carrier)
    {
        if (carrier is not null && !_members.Contains(carrier))
            _members.Add(carrier);
    }

    public void RemoveMember(RailCarrierComponent carrier) => _members.Remove(carrier);

    public void ClearMembers() => _members.Clear();

    /// <summary>Puts every derailed member back on the rail at its nearest track point.</summary>
    public void RerailAll()
    {
        for (int i = 0; i < _members.Count; i++)
        {
            if (_members[i].IsDerailed)
                _members[i].Rerail();
        }
    }

    public override IWorldElement BuildUI() => new Element();
}
