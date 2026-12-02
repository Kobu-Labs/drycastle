using System.Numerics;
using Drycastle.ShooterCore.Citizens;
using Drycastle.ShooterCore.Events;
using Drycastle.ShooterCore.Net;
using Drycastle.ShooterCore.Soccer;
using Xunit;

namespace Drycastle.ShooterCore.Tests.Soccer;

/// <summary>The Soccer event on the wire (#509): the Footballer and ball entities, the board and effect codecs, the hit ids and the event kind.</summary>
public class SoccerWireTests
{
    static SoccerMatch Make() => new(new SoccerConfig(), new Pitch(new Vector3(10, 4, -20), 0.6f, 60, 36, 5, 2), 2);

    [Fact]
    public void AFootballerSerialisesItsLookStateTeamAndRole()
    {
        var m = Make();
        var f = m.Footballers.First(x => x.Team == SoccerTeam.Away && x.Role == FootballerRole.Defender);
        var e = new FootballerEntity(m, f, 777, CitizenRules.FirstFootballerHitId, (_, _) => 4.5f);
        var s = e.Serialize();
        Assert.Equal(777, s.Owner);
        Assert.Equal(f.State, FootballerRules.StateOf(s.State));
        Assert.True(FootballerRules.AliveOf(s.Hp));
        Assert.Equal(SoccerTeam.Away, FootballerRules.TeamOf(s.Hp));
        Assert.Equal(FootballerRole.Defender, FootballerRules.RoleOf(s.Hp));
        Assert.Equal(4.5f, e.Feet.Y, 2);
        var local = m.Pitch.ToLocal(e.Feet);
        Assert.Equal(f.Position.X, local.X, 2);
        Assert.Equal(f.Position.Y, local.Y, 2);

        e.OnDamage(10, 3);
        Assert.False(f.Alive);
        Assert.False(FootballerRules.AliveOf(e.Serialize().Hp));
        Assert.Equal(FootballerState.Dead, FootballerRules.StateOf(e.Serialize().State));
    }

    [Fact]
    public void TheBallSitsOnTheGroundByItsRadius()
    {
        var m = Make();
        var b = new SoccerBallEntity(m, (_, _) => 2f);
        Assert.Equal(2f + m.Config.BallRadiusM, b.Centre.Y, 3);
        Assert.Equal((byte)BallPossession.Loose, b.Serialize().State);
    }

    [Fact]
    public void TheBoardAndTheEffectsRoundTrip()
    {
        var board = new SoccerBoard(true, SoccerPhase.Goal, 3, 1, 123.5f, new Vector3(1, 2, 3), 0.4f, 60, 36, 5, 2);
        Assert.Equal(board, SoccerCodec.DecodeBoard(SoccerCodec.EncodeBoard(board)));
        Assert.False(SoccerCodec.DecodeBoard(SoccerCodec.EncodeBoard(SoccerBoard.Off))!.Value.Active);
        Assert.Null(SoccerCodec.DecodeBoard(new byte[3]));
        var fx = new SoccerFx(SoccerFxKind.WhistleFullTime, new Vector3(-4, 5, 6));
        Assert.Equal(fx, SoccerCodec.DecodeFx(SoccerCodec.EncodeFx(fx)));
        Assert.Null(SoccerCodec.DecodeFx(new byte[] { 99, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
    }

    [Fact]
    public void FootballersHaveTheirOwnHitIdsInTheCitizensRange()
    {
        Assert.True(CitizenRules.IsHitId(CitizenRules.FirstFootballerHitId));
        Assert.Equal(CitizenRules.FirstHitId + CitizenRules.CrowdHitIdCount, (int)CitizenRules.FirstFootballerHitId);
        Assert.Equal(CitizenRules.FirstFootballerHitId + CitizenRules.FootballerHitIdCount, (int)CitizenRules.FirstWorkerHitId);
        Assert.True(new SoccerConfig().TeamSize * 2 <= CitizenRules.FootballerHitIdCount);
        Assert.Contains(EventBook.Soccer, EventBook.Startable);
    }

    [Fact]
    public void TheEntityTypesAreFree()
    {
        var r = new WorldEntityRegistry();
        FootballerRules.Register(r);
        SoccerBallRules.Register(r);
        FootballerRules.Register(r); // idempotent
        Assert.Equal("footballer", r.Find(FootballerRules.TypeId)!.Name);
        Assert.Equal("soccer_ball", r.Find(SoccerBallRules.TypeId)!.Name);
    }
}
