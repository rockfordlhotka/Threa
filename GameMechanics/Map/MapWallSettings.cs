using System;
using Csla.Core;
using Csla.Serialization.Mobile;
using Threa.Dal.Dto;

namespace GameMechanics.Map;

/// <summary>
/// The settings the wall editor changes on one wall (the criterion of <see cref="MapWallEditor"/> and
/// <see cref="SceneWallEditor"/>): its id, door kind, object outline, Move/Sight/Light, one-way side,
/// cover, door state and (stage 22) a secret door's notice TV, and the door state the edit started from (<see cref="MapWallChanges.Update"/>
/// changes the stored state only if the GM changed it). Not its ends, layer or import flag.
/// </summary>
public sealed class MapWallSettings : IMobileObject
{
    public Guid Id { get; set; }
    public MapDoorKind Door { get; set; }
    public bool IsObject { get; set; }
    public MapWallRestriction Move { get; set; } = MapWallRestriction.Normal;
    public MapWallRestriction Sight { get; set; } = MapWallRestriction.Normal;
    public MapWallRestriction Light { get; set; } = MapWallRestriction.Normal;
    public MapWallDirection Direction { get; set; }
    public MapWallCover Cover { get; set; }
    public MapDoorState DoorState { get; set; }

    /// <summary>The door's state when the GM picked the wall to edit.</summary>
    public MapDoorState StateEditStartedFrom { get; set; }

    /// <summary>A secret door's notice TV (stage 22; null: only the GM reveals it).</summary>
    public int? NoticeTV { get; set; }

    /// <summary>The settings of an edited copy of a wall, and the state the edit started from.</summary>
    public static MapWallSettings From(MapWallDto wall, MapDoorState stateEditStartedFrom) => new()
    {
        Id = wall.Id,
        Door = wall.Door,
        IsObject = wall.IsObject,
        Move = wall.Move,
        Sight = wall.Sight,
        Light = wall.Light,
        Direction = wall.Direction,
        Cover = wall.Cover,
        DoorState = wall.DoorState,
        StateEditStartedFrom = stateEditStartedFrom,
        NoticeTV = wall.NoticeTV
    };

    /// <summary>A wall with these settings (no ends), for <see cref="MapWallChanges.Update"/>.</summary>
    public MapWallDto ToWall() => new()
    {
        Id = Id,
        Door = Door,
        IsObject = IsObject,
        Move = Move,
        Sight = Sight,
        Light = Light,
        Direction = Direction,
        Cover = Cover,
        DoorState = DoorState,
        NoticeTV = NoticeTV
    };

    public void GetState(SerializationInfo info)
    {
        info.AddValue(nameof(Id), Id);
        info.AddValue(nameof(Door), (int)Door);
        info.AddValue(nameof(IsObject), IsObject);
        info.AddValue(nameof(Move), (int)Move);
        info.AddValue(nameof(Sight), (int)Sight);
        info.AddValue(nameof(Light), (int)Light);
        info.AddValue(nameof(Direction), (int)Direction);
        info.AddValue(nameof(Cover), (int)Cover);
        info.AddValue(nameof(DoorState), (int)DoorState);
        info.AddValue(nameof(StateEditStartedFrom), (int)StateEditStartedFrom);
        info.AddValue("HasNoticeTV", NoticeTV.HasValue);
        info.AddValue(nameof(NoticeTV), NoticeTV ?? 0);
    }

    public void SetState(SerializationInfo info)
    {
        Id = info.GetValue<Guid>(nameof(Id));
        Door = (MapDoorKind)info.GetValue<int>(nameof(Door));
        IsObject = info.GetValue<bool>(nameof(IsObject));
        Move = (MapWallRestriction)info.GetValue<int>(nameof(Move));
        Sight = (MapWallRestriction)info.GetValue<int>(nameof(Sight));
        Light = (MapWallRestriction)info.GetValue<int>(nameof(Light));
        Direction = (MapWallDirection)info.GetValue<int>(nameof(Direction));
        Cover = (MapWallCover)info.GetValue<int>(nameof(Cover));
        DoorState = (MapDoorState)info.GetValue<int>(nameof(DoorState));
        StateEditStartedFrom = (MapDoorState)info.GetValue<int>(nameof(StateEditStartedFrom));
        NoticeTV = info.GetValue<bool>("HasNoticeTV") ? info.GetValue<int>(nameof(NoticeTV)) : null;
    }

    public void GetChildren(SerializationInfo info, MobileFormatter formatter)
    {
        // No children
    }

    public void SetChildren(SerializationInfo info, MobileFormatter formatter)
    {
        // No children
    }
}
