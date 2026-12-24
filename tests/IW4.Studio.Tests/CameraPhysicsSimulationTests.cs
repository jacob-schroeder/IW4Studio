using System.Numerics;
using IW4.Formats.XModel;
using IW4.Radiant.Desktop.Editing;
using IW4.Radiant.Desktop.MapSource;
using IW4.Radiant.Desktop.Materials;
using IW4.Radiant.Desktop.Viewports.Camera;
using JoltPhysicsSharp;
using Xunit;

namespace IW4.Studio.Tests;

public sealed class CameraPhysicsSimulationTests
{
    [Fact]
    public void Rigid_body_world_steps_a_native_body_and_releases_it_twice_safely()
    {
        Assert.True(CameraWalkSimulation.FoundationAvailable);
        var world = CameraRigidBodyWorld.Create(1024);
        try
        {
            Assert.Equal(-800f, world.Physics.Gravity.Z);
            using var settings = new BoxShapeSettings(new Vector3(0.5f));
            Shape shape = settings.Create();
            world.TrackShape(shape);
            using var bodySettings = new BodyCreationSettings(shape, new Vector3(0, 0, 5),
                Quaternion.Identity, MotionType.Dynamic, CameraRigidBodyWorld.MovingLayer);
            BodyID id = world.Physics.BodyInterface.CreateAndAddBody(bodySettings, Activation.Activate);
            Assert.False(id.IsInvalid);
            world.TrackBody(id);

            float before = world.Physics.BodyInterface.GetPosition(id).Z;
            Assert.Equal(PhysicsUpdateError.None, world.Physics.Update(1f / 60f, 1, world.Jobs));
            float after = world.Physics.BodyInterface.GetPosition(id).Z;
            Assert.True(float.IsFinite(after));
            Assert.True(after < before);
        }
        finally
        {
            world.Dispose();
            world.Dispose();
        }
    }

    [Fact]
    public async Task Glass_preview_moves_real_fragments_and_honors_cancellation_and_disposal()
    {
        var session = new EditorSession();
        AddFloor(session);
        var pane = MapBrush.CreateBox(new(-16, -16, 5), new(16, 16, 5.25f), "solid");
        BrushContents.Set(pane, BrushKind.BreakableGlass);
        BrushGlass.Set(pane, "solid", "glass_default");
        session.Document.World.Brushes.Add(pane);
        session.Select(pane);
        Assert.True(CameraGlassShatterSimulation.CanStart(session));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CameraGlassShatterSimulation.CreateAsync(
            session, SolidMaterial, new Vector3(0, 0, 10), -Vector3.UnitZ,
            new CancellationToken(canceled: true)));
        var simulation = await CameraGlassShatterSimulation.CreateAsync(session, SolidMaterial,
            new Vector3(0, 0, 10), -Vector3.UnitZ, CancellationToken.None);
        try
        {
            Assert.True(simulation.ShardCount > 1);
            Assert.Contains(pane, simulation.Sources);
            Assert.Equal(simulation.ShardCount, simulation.DrawTransforms.Count);
            Assert.All(simulation.DrawTransforms.Values, transform => Assert.Equal(Matrix4x4.Identity, transform));
            simulation.Step(1f / 60f);
            Assert.True(simulation.CapturePoses());
            Assert.True(simulation.DrawTransforms.Values.Count(transform =>
                float.IsFinite(transform.Translation.Z) && transform != Matrix4x4.Identity) > 1);
        }
        finally
        {
            simulation.Dispose();
            simulation.Dispose();
        }
        Assert.Throws<ObjectDisposedException>(() => simulation.Step(1f / 60f));
    }

    [Fact]
    public async Task Model_placement_moves_two_bodies_then_resets_and_honors_lifecycle()
    {
        var session = new EditorSession();
        AddFloor(session);
        var first = ModelEntity("0 0 5");
        var second = ModelEntity("3 0 7");
        session.Document.Entities.AddRange([first, second]);
        session.SelectRange([first, second]);
        Assert.True(CameraPrefabPlacementSimulation.CanStart(session));
        var model = ModelSource();
        XModelSource? ResolveModel(string name) => name == "crate" ? model : null;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CameraPrefabPlacementSimulation.CreateAsync(
            session, SolidMaterial, ResolveModel, new CancellationToken(canceled: true)));
        var simulation = await CameraPrefabPlacementSimulation.CreateAsync(session, SolidMaterial,
            ResolveModel, CancellationToken.None);
        try
        {
            Assert.Equal(2, simulation.ObjectCount);
            Assert.Equal(Matrix4x4.Identity, simulation.DrawTransforms[first]);
            Assert.Equal(Matrix4x4.Identity, simulation.DrawTransforms[second]);
            simulation.Step(1f / 60f);
            Assert.True(simulation.CapturePoses());
            Assert.True(simulation.HasChanges);
            Assert.True(simulation.DrawTransforms[first].Translation.Z < 0);
            Assert.True(simulation.DrawTransforms[second].Translation.Z < 0);
            Assert.True(simulation.Reset());
            Assert.False(simulation.HasChanges);
            Assert.Equal(Matrix4x4.Identity, simulation.DrawTransforms[first]);
            Assert.Equal(Matrix4x4.Identity, simulation.DrawTransforms[second]);
        }
        finally
        {
            simulation.Dispose();
            simulation.Dispose();
        }
        Assert.Throws<ObjectDisposedException>(() => simulation.Step(1f / 60f));
    }

    private static MaterialSource SolidMaterial(string name) => new(name, "", false, default);

    private static void AddFloor(EditorSession session) => session.Document.World.Brushes.Add(
        MapBrush.CreateBox(new(-40, -40, -2), new(40, 40, -1), "solid"));

    private static MapEntity ModelEntity(string origin)
    {
        var entity = new MapEntity();
        entity.Properties["classname"] = "misc_model";
        entity.Properties["model"] = "crate";
        entity.Properties["origin"] = origin;
        return entity;
    }

    private static XModelSource ModelSource()
    {
        Vector3[] corners =
        [
            new(-0.5f, -0.5f, -0.5f), new(0.5f, -0.5f, -0.5f),
            new(-0.5f, 0.5f, -0.5f), new(0.5f, 0.5f, -0.5f),
            new(-0.5f, -0.5f, 0.5f), new(0.5f, -0.5f, 0.5f),
            new(-0.5f, 0.5f, 0.5f), new(0.5f, 0.5f, 0.5f)
        ];
        var vertices = corners.Select(position => new XModelExportVertex(position, [])).ToArray();
        var first = new XModelExportCorner(0, Vector3.UnitZ, Vector4.One, Vector2.Zero);
        var second = new XModelExportCorner(1, Vector3.UnitZ, Vector4.One, Vector2.UnitX);
        var third = new XModelExportCorner(2, Vector3.UnitZ, Vector4.One, Vector2.UnitY);
        var document = new XModelExportDocument([], vertices,
            [new XModelExportTriangle(0, 0, first, second, third)],
            [new XModelExportObject("surf0")], [new XModelExportMaterial("solid", "")]);
        return new XModelSource("crate", document);
    }
}
