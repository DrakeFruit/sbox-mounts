using System;

namespace Source1.Portals;

/// <summary>
/// Carrying an object through a portal: Portal's player tracks which side of a portal their held object is on
/// (m_bHeldObjectOnOppositeSideOfPortal) and moves the carry target through that portal. Here the side is found from
/// where the object is, so it works the same whichever of the player or the object went through, on any machine.
/// </summary>
public sealed partial class PortalSurface : IScenePhysicsEvents
{
	/// <summary>How much closer a target through a portal must be before a held object switches to it.</summary>
	const float HoldSwitchMargin = 16;

	/// <summary>The farthest a held object can be from its carry target and still be thought of as through a portal.</summary>
	const float HoldThroughReach = 256;

	sealed class HeldThrough { public PortalSurface Portal; }

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameObject, HeldThrough> HeldSides = new();

	/// <summary>
	/// The carry target for <paramref name="held"/>, moved through a portal when the object is on the other side of
	/// one from whoever holds it. <paramref name="target"/> is where the holder would carry it without portals and
	/// <paramref name="current"/> is where the object is now.
	/// </summary>
	public static Transform CarryTarget( GameObject held, Transform target, Vector3 current )
	{
		if ( !held.IsValid() || held.Scene is not { } scene ) return target;
		var side = HeldSides.GetOrCreateValue( held );
		var chosen = side.Portal is { IsValid: true, Active: true, IsLinked: true } ? side.Portal : null;
		var best = chosen is null ? target.Position.Distance( current ) : chosen.Through( target ).Position.Distance( current );

		var direct = target.Position.Distance( current );
		if ( chosen is not null && direct + HoldSwitchMargin < best )
		{
			chosen = null;
			best = direct;
		}
		foreach ( var portal in scene.GetAllComponents<PortalSurface>() )
		{
			if ( portal == chosen || !portal.Active || !portal.IsLinked ) continue;
			var through = portal.Through( target ).Position;
			// The target has to be in front of this portal, the way into it, for the object to be through it.
			if ( Vector3.Dot( target.Position - portal.WorldPosition, portal.WorldRotation.Forward ) > HoldThroughReach ) continue;
			var distance = through.Distance( current );
			if ( distance > HoldThroughReach || distance + HoldSwitchMargin >= best ) continue;
			chosen = portal;
			best = distance;
		}
		side.Portal = chosen;
		return chosen is null ? target : chosen.Through( target );
	}

	/// <summary>
	/// The sandbox physgun drives what it holds with a control joint to a keyframed handle body it places at the aim.
	/// Before each physics step, move each handle through a portal when the object it holds is on the other side.
	/// The handle isn't exposed, so it's found as the shapeless keyframed body nearest the physgun's aim point.
	/// </summary>
	void IScenePhysicsEvents.PrePhysicsStep()
	{
		// Once per step, by whichever portal comes first.
		if ( !IsLinked || Scene.GetAllComponents<PortalSurface>().FirstOrDefault( p => p.Active && p.IsLinked ) != this ) return;

		if ( _physgunSearch > 1 )
		{
			_physgunSearch = 0;
			Physguns.Clear();
			foreach ( var player in Scene.GetAllComponents<PlayerController>() )
				Physguns.AddRange( player.GameObject.Root.GetComponentsInChildren<Component>( true ).Where( c => c.GetType().Name == "Physgun" ).Select( c => (c, player) ) );
		}

		List<PhysicsBody> handles = null;
		foreach ( var (physgun, player) in Physguns )
		{
			if ( !physgun.IsValid() || !physgun.Active || physgun.IsProxy || !player.IsValid() ) continue;
			if ( TypeLibrary.GetPropertyValue( physgun, "_state" ) is not { } state ) continue;
			if ( TypeLibrary.GetPropertyValue( state, "Body" ) is not Rigidbody { IsValid: true, PhysicsBody: { IsValid: true } held } ) continue;
			if ( TypeLibrary.GetPropertyValue( state, "GrabDistance" ) is not float distance ) continue;

			handles ??= Scene.PhysicsWorld.Bodies.Where( b => b.BodyType == PhysicsBodyType.Keyframed && b.ShapeCount == 0 && !b.GameObject.IsValid() ).ToList();
			var eye = player.EyeTransform;
			var aim = eye.Position + eye.Rotation.Forward * distance;
			var reach = held.GetBounds().Size.Length + 64;
			var handle = handles.Where( b => b.Position.Distance( aim ) < reach )
				.OrderBy( b => b.Position.DistanceSquared( aim ) ).FirstOrDefault();
			if ( handle is null ) continue;
			var carry = CarryTarget( held.GameObject, handle.Transform, held.MassCenter );
			if ( carry != handle.Transform ) handle.Transform = carry;
		}
	}

	void IScenePhysicsEvents.PostPhysicsStep() { }

	static readonly List<(Component Physgun, PlayerController Player)> Physguns = [];
	static RealTimeSince _physgunSearch = 2;

	/// <summary>Whether a held object's carry target currently goes through a portal.</summary>
	public static bool IsCarriedThrough( GameObject held ) =>
		held.IsValid() && HeldSides.TryGetValue( held, out var side ) && side.Portal is { IsValid: true, Active: true, IsLinked: true };
}
