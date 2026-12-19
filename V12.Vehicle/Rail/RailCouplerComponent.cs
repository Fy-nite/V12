using System;
using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;

namespace V12.Vehicle.Rail;

/// <summary>
/// Links this carriage's front end to another carrier's rear end with a
/// ball-socket joint (a free hinge in pitch, yaw and roll, like a real
/// coupler). Each coupler owns only its <see cref="FrontPartner"/> link; the
/// partner's rear anchor is read from its <see cref="RailCouplerComponent"/>.
/// When the two anchors drift further apart than <see cref="BreakDistance"/>
/// the joint is removed and <see cref="Broken"/> fires, which is how a derailed
/// carriage tears itself away from the rest of the consist.
/// </summary>
[ComponentEntry("PHYSICS", "Rail Coupler", SortOrder = 24, Icon = "link")]
public sealed class RailCouplerComponent : ComponentBase
{
    public override string Name => "Rail Coupler";
    public override string Description => "Ball-socket coupling between rail carriages with a break distance";

    /// <summary>Front coupling anchor in this carriage's local space.</summary>
    public Vector3 FrontAnchor { get; set; } = new(0f, 0f, -2f);

    /// <summary>Rear coupling anchor in this carriage's local space (read by the carriage behind).</summary>
    public Vector3 RearAnchor { get; set; } = new(0f, 0f, 2f);

    /// <summary>Direct reference to the carriage ahead. When null, <see cref="FrontPartnerName"/> is used.</summary>
    [BsonIgnore]
    public RailCarrierComponent? FrontPartner { get; set; }

    /// <summary>Direct reference to the carriage behind (informational; the partner's front link creates the joint).</summary>
    [BsonIgnore]
    public RailCarrierComponent? RearPartner { get; set; }

    /// <summary>Element name of the carriage ahead when <see cref="FrontPartner"/> is not set.</summary>
    public string FrontPartnerName { get; set; } = string.Empty;

    /// <summary>Element name of the carriage behind when <see cref="RearPartner"/> is not set.</summary>
    public string RearPartnerName { get; set; } = string.Empty;

    /// <summary>Anchor separation in metres at which the coupler snaps.</summary>
    public float BreakDistance { get; set; } = 0.45f;

    /// <summary>Coupler spring frequency, Hz. Low enough that an imperfect spawn pose settles without a yank.</summary>
    public float Frequency { get; set; } = 4f;

    public float DampingRatio { get; set; } = 1f;

    /// <summary>Force cap for the coupler joint, newtons. Also the most a coupling can drag its neighbour.</summary>
    public float MaximumForce { get; set; } = 120_000f;

    [BsonIgnore]
    public bool IsCoupled => _constraint is { IsValid: true };

    [BsonIgnore]
    public bool FrontBroken { get; private set; }

    public event Action<RailCouplerComponent, RailCarrierComponent?>? Coupled;
    public event Action<RailCouplerComponent, RailCarrierComponent?>? Broken;

    private IPhysicsConstraint? _constraint;
    private RailCarrierComponent? _boundPartner;
    private bool _attached;
    private bool _warnedNoJoint;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _attached = true;
        FrontBroken = false;
        _constraint = null;
        _boundPartner = null;
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        ReleaseConstraint();
        _attached = false;
        base.OnDetach(worldElement);
    }

    /// <summary>
    /// Removes the joint and clears the broken flag, so the coupling is created
    /// again on the next tick once both bodies are present. Use it after
    /// re-placing carriages on the rail (for example a demo reset).
    /// </summary>
    public void ResetLink()
    {
        ReleaseConstraint();
        FrontBroken = false;
    }

    /// <summary>Remove the joint and mark this coupling broken (manual uncoupling).</summary>
    public void Uncouple()
    {
        if (_constraint is null)
            return;

        RailCarrierComponent? partner = _boundPartner;
        ReleaseConstraint();
        FrontBroken = true;
        Broken?.Invoke(this, partner);
    }

    public override void Update(float deltaTime)
    {
        if (!_attached || Owner is not { } owner || GameRoot.Instance is not { } root || FrontBroken)
            return;

        RailCarrierComponent? partner = FrontPartner ?? ResolvePartner(root, FrontPartnerName);
        if (partner is null)
            return;

        IPhysicsBody? bodyA = owner.GetComponent<PhysicsBodyComponent>()?.Body;
        IPhysicsBody? bodyB = partner.Body;
        if (bodyA is null || bodyB is null)
            return;

        Vector3 partnerRearAnchor =
            partner.Owner?.GetComponent<RailCouplerComponent>()?.RearAnchor ?? Vector3.Zero;

        if (_constraint is null)
        {
            var backend = root.PhysicsBackend;
            if (backend is null)
                return;

            _constraint = backend.CreateBallSocketServo(
                bodyA, FrontAnchor,
                bodyB, partnerRearAnchor,
                Frequency, DampingRatio, MaximumForce);

            if (_constraint is null)
            {
                if (!_warnedNoJoint)
                {
                    _warnedNoJoint = true;
                    GameRoot.Log?.Warning(
                        "[RailCoupler] Physics backend has no ball-socket joints; carriage '{Owner}' stays uncoupled",
                        owner.Name);
                }

                return;
            }

            _boundPartner = partner;
            Coupled?.Invoke(this, partner);
            return;
        }

        if (!_constraint.IsValid)
        {
            RailCarrierComponent? bound = _boundPartner;
            ReleaseConstraint();
            FrontBroken = true;
            Broken?.Invoke(this, bound);
            return;
        }

        Vector3 worldA = bodyA.Position + Vector3.Transform(FrontAnchor, bodyA.Rotation);
        Vector3 worldB = bodyB.Position + Vector3.Transform(partnerRearAnchor, bodyB.Rotation);
        if (Vector3.Distance(worldA, worldB) > BreakDistance)
        {
            RailCarrierComponent? bound = _boundPartner;
            ReleaseConstraint();
            FrontBroken = true;
            Broken?.Invoke(this, bound);
        }
    }

    private void ReleaseConstraint()
    {
        if (_constraint is { } constraint && GameRoot.Instance is { } root)
        {
            try
            {
                root.PhysicsBackend?.RemoveConstraint(constraint);
            }
            catch
            {
                // Teardown must not throw; the backend may already be gone.
            }
        }

        _constraint = null;
        _boundPartner = null;
    }

    private static RailCarrierComponent? ResolvePartner(GameRoot root, string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        IWorldElement? element = root.FindElement(e =>
            e.Name == name && e.GetComponent<RailCarrierComponent>() is not null);
        return element?.GetComponent<RailCarrierComponent>();
    }

    public override IWorldElement BuildUI() => new Element();
}
