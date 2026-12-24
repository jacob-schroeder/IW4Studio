using System.Numerics;
using JoltPhysicsSharp;

namespace IW4.Radiant.Desktop.Viewports.Camera;

internal sealed class CameraRigidBodyWorld : IDisposable
{
    internal static readonly ObjectLayer StaticLayer = 0, MovingLayer = 1;
    private const float Gravity = 800;

    private readonly ObjectLayerPairFilterTable _pairFilter;
    private readonly BroadPhaseLayerInterfaceTable _broadPhase;
    private readonly ObjectVsBroadPhaseLayerFilterTable _broadPhaseFilter;
    private readonly List<Shape> _shapes = [];
    private readonly List<BodyID> _bodyIds = [];
    private bool _disposed;

    private CameraRigidBodyWorld(ObjectLayerPairFilterTable pairFilter,
        BroadPhaseLayerInterfaceTable broadPhase, ObjectVsBroadPhaseLayerFilterTable broadPhaseFilter,
        PhysicsSystem physics, JobSystemThreadPool jobs)
    {
        _pairFilter = pairFilter;
        _broadPhase = broadPhase;
        _broadPhaseFilter = broadPhaseFilter;
        Physics = physics;
        Jobs = jobs;
    }

    internal PhysicsSystem Physics { get; }
    internal JobSystemThreadPool Jobs { get; }

    internal static CameraRigidBodyWorld Create(int maxBodies)
    {
        ObjectLayerPairFilterTable? pairFilter = null;
        BroadPhaseLayerInterfaceTable? broadPhase = null;
        ObjectVsBroadPhaseLayerFilterTable? broadPhaseFilter = null;
        PhysicsSystem? physics = null;
        JobSystemThreadPool? jobs = null;
        try
        {
            pairFilter = new ObjectLayerPairFilterTable(2);
            pairFilter.EnableCollision(StaticLayer, MovingLayer);
            pairFilter.EnableCollision(MovingLayer, MovingLayer);
            broadPhase = new BroadPhaseLayerInterfaceTable(2, 2);
            broadPhase.MapObjectToBroadPhaseLayer(StaticLayer, 0);
            broadPhase.MapObjectToBroadPhaseLayer(MovingLayer, 1);
            broadPhaseFilter = new ObjectVsBroadPhaseLayerFilterTable(broadPhase, 2, pairFilter, 2);
            physics = new PhysicsSystem(new PhysicsSystemSettings
            {
                MaxBodies = maxBodies,
                ObjectLayerPairFilter = pairFilter,
                BroadPhaseLayerInterface = broadPhase,
                ObjectVsBroadPhaseLayerFilter = broadPhaseFilter
            });
            physics.Gravity = -Vector3.UnitZ * Gravity;
            jobs = new JobSystemThreadPool();
            return new CameraRigidBodyWorld(pairFilter, broadPhase, broadPhaseFilter, physics, jobs);
        }
        catch
        {
            physics?.Dispose();
            jobs?.Dispose();
            broadPhaseFilter?.Dispose();
            broadPhase?.Dispose();
            pairFilter?.Dispose();
            throw;
        }
    }

    internal void TrackShape(Shape shape) => _shapes.Add(shape);
    internal void TrackBody(BodyID id) => _bodyIds.Add(id);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (BodyID id in _bodyIds) Physics.BodyInterface.RemoveAndDestroyBody(id);
        Physics.Dispose();
        Jobs.Dispose();
        foreach (Shape shape in _shapes) shape.Dispose();
        _broadPhaseFilter.Dispose();
        _broadPhase.Dispose();
        _pairFilter.Dispose();
    }
}
