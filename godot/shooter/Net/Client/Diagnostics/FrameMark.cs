using Godot;
using Drycastle.ShooterCore.Diagnostics;

namespace Drycastle.Shooter.Net.Client.Diagnostics;

/// <summary>
/// The marks of the frame parts (<see cref="ClientProf.F"/>): one node runs first and one last in every physics and process pass, and the first
/// also takes the frame's signals. Added by <see cref="ReportClient"/>; a timestamp and an array add per mark.
/// </summary>
public sealed partial class FrameMark : Node
{
    /// <summary>The node that runs last in both passes (else first, and the one on the signals).</summary>
    public bool Last;

    public override void _Ready()
    {
        ProcessMode = ProcessModeEnum.Always;
        ProcessPriority = ProcessPhysicsPriority = Last ? int.MaxValue : int.MinValue;
        if (Last) return;
        GetTree().ProcessFrame += OnSignal;
        RenderingServer.FramePreDraw += OnPreDraw;
        RenderingServer.FramePostDraw += OnPostDraw;
    }

    public override void _ExitTree()
    {
        if (Last) return;
        GetTree().ProcessFrame -= OnSignal;
        RenderingServer.FramePreDraw -= OnPreDraw;
        RenderingServer.FramePostDraw -= OnPostDraw;
    }

    public override void _PhysicsProcess(double delta) => ClientProf.Mark(Last ? ClientProf.F.PhysicsServer : ClientProf.F.Physics);
    public override void _Process(double delta) => ClientProf.Mark(Last ? ClientProf.F.PreDraw : ClientProf.F.Process);
    void OnSignal() => ClientProf.Mark(ClientProf.F.Signal);
    void OnPreDraw() => ClientProf.Mark(ClientProf.F.Draw);
    void OnPostDraw() => ClientProf.Mark(ClientProf.F.PostDraw);
}
