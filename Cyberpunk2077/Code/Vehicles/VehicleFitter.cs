namespace Cyberpunk2077;

// A copy of the buggy prefab fitted to the car. The buggy's components are the sandbox game's, which a mount can't reference,
// so they're found and set by name. The driver's hand and foot targets keep the buggy's rotations in the body's space and
// move to where the car's steering wheel and pedals are.
internal static class VehicleFitter
{
	public const string BuggyPrefab = "vehicles/buggy/buggy.prefab";

	// Kilograms, without wheels
	const float Mass = 1400;

	// Inches: about how far the buggy's springs settle under a car's weight, so it rests where the model has it
	const float SpringLength = 5.5f;

	// Degrees at full lock, further than the buggy's as cars' do
	const float SteeringWheelAngle = 160;

	// From the seat bone. Puts the sitting player's hips just above and behind it, on the cushion
	static readonly Vector3 SitOffset = new( 16, 0, -16 );
	static readonly Vector3 EyeOffset = new( -3, 0, 31 );

	const float ExitClearance = 24;

	public static GameObject Create( string title, Model model, VehicleLayout layout, TweakDb tweaks, string record )
	{
		var prefab = ResourceLibrary.Get<PrefabFile>( BuggyPrefab );
		if ( prefab is null ) return null;

		var root = GameObject.Clone( prefab );
		root.BreakFromPrefab();
		root.Name = title;
		root.WorldTransform = Transform.Zero;

		if ( root.GetComponent<SkinnedModelRenderer>( true ) is not { } renderer ) return null;

		var buggy = renderer.Model;
		renderer.Model = model;

		if ( root.GetComponent<Prop>( true ) is { } prop ) prop.Model = model;
		if ( root.GetComponent<ModelCollider>( true ) is { } collider ) collider.Model = model;

		FitHandling( Find( root, "FourWheelVehicle" ), layout, tweaks, record );
		FitSeat( root, layout );
		FitControls( root, buggy, layout );
		FitLights( root, layout );

		if ( Find( root, "VehicleCamera" ) is { } camera && buggy is not null && buggy.Bounds.Size.x > 0 )
		{
			var scale = Math.Clamp( layout.Bounds.Size.x / buggy.Bounds.Size.x, 1, 1.6f );
			Scale( camera, "Distance", scale );
			Scale( camera, "Height", scale );
		}

		return root;
	}

	public static void Refit( GameObject root, VehicleLayout original, VehicleLayout layout, Func<string, Transform?> originalControl )
	{
		if ( Find( root, "FourWheelVehicle" ) is { } vehicle )
		{
			void Axle( string name, float radius, float width )
			{
				var axle = TypeLibrary.GetPropertyValue( vehicle, name );
				Set( axle, "WheelRadius", radius );
				Set( axle, "TyreWidth", width );
			}

			Axle( "FrontAxle", layout.FrontRadius, layout.FrontWidth );
			Axle( "RearAxle", layout.RearRadius, layout.RearWidth );
			Set( TypeLibrary.GetPropertyValue( vehicle, "Body" ), "MassCenterOverride",
				new Vector3( layout.Bounds.Center.x, 0, (layout.FrontRadius + layout.RearRadius) / 2 + 6 ) );
			Set( vehicle, "SteeringWheelAxis", layout.SteeringAxis );
		}

		FitSeat( root, layout );
		FitLights( root, layout );

		void Move( string name, Transform oldRest, Transform newRest, Vector3 offset )
		{
			var target = root.GetAllObjects( true ).FirstOrDefault( o => o.Name == name );
			if ( target is null || originalControl( name ) is not { } control ) return;
			var oldPlacement = oldRest.ToWorld( control );
			target.LocalTransform = newRest.ToLocal( oldPlacement.WithPosition( oldPlacement.Position + offset ) );
		}

		Move( "Hand L Position", original.SteeringWheel, layout.SteeringWheel, layout.LeftHand - original.LeftHand );
		Move( "Hand R Position", original.SteeringWheel, layout.SteeringWheel, layout.RightHand - original.RightHand );
		Move( "Foot Gas", original.GasPedal, layout.GasPedal, layout.GasPedal.Position - original.GasPedal.Position );
		Move( "Foot Brake", original.BrakePedal, layout.BrakePedal, layout.BrakePedal.Position - original.BrakePedal.Position );
		Move( "Foot Clutch", original.ClutchPedal, layout.ClutchPedal, layout.ClutchPedal.Position - original.ClutchPedal.Position );
		if ( root.GetAllObjects( true ).FirstOrDefault( o => o.Name == "Hand Horn Position" ) is { } horn )
			horn.WorldPosition = root.WorldTransform.PointToWorld( layout.SteeringWheel.Position );
	}

	static Component Find( GameObject root, string type ) => root.Components.GetAll( FindMode.EverythingInSelf ).FirstOrDefault( c => c.GetType().Name == type );

	static void Set( object target, string property, object value )
	{
		if ( target is null || !TypeLibrary.SetProperty( target, property, value ) )
			Log.Warning( $"Couldn't set {target?.GetType().Name}.{property} on a vehicle" );
	}

	static void Scale( object target, string property, float scale )
	{
		if ( TypeLibrary.GetPropertyValue( target, property ) is float value ) Set( target, property, value * scale );
	}

	static void FitHandling( Component vehicle, VehicleLayout layout, TweakDb tweaks, string record )
	{
		if ( vehicle is null ) return;

		void Axle( string axle, float radius, float width )
		{
			var parameters = TypeLibrary.GetPropertyValue( vehicle, axle );
			Set( parameters, "WheelRadius", radius );
			Set( parameters, "TyreWidth", width );
			Set( parameters, "SpringAdditionalLength", SpringLength );
		}

		Axle( "FrontAxle", layout.FrontRadius, layout.FrontWidth );
		Axle( "RearAxle", layout.RearRadius, layout.RearWidth );

		var body = TypeLibrary.GetPropertyValue( vehicle, "Body" );
		var mass = Mass;
		if ( tweaks is not null && tweaks.TryGetId( TweakDb.Id( record + ".vehDriveModelData" ), out var drive ) )
		{
			// The sandbox adds its virtual wheels to the body mass; TweakDB's total is the rigid body's mass.
			var front = TypeLibrary.GetPropertyValue( vehicle, "FrontAxle" );
			var rear = TypeLibrary.GetPropertyValue( vehicle, "RearAxle" );
			if ( front is not null && rear is not null
				&& tweaks.TryGetFloat( TweakDb.Append( drive, ".total_mass" ), out var totalMass )
				&& TypeLibrary.GetPropertyValue( front, "WheelMass" ) is float frontMass
				&& TypeLibrary.GetPropertyValue( rear, "WheelMass" ) is float rearMass
				&& float.IsFinite( totalMass ) && float.IsFinite( frontMass ) && float.IsFinite( rearMass )
				&& frontMass >= 0 && rearMass >= 0 && totalMass > 2 * (frontMass + rearMass) )
				mass = totalMass - 2 * (frontMass + rearMass);

			if ( tweaks.TryGetFloat( TweakDb.Append( drive, ".maxWheelTurnDeg" ), out var steering ) && float.IsFinite( steering ) && steering > 0 && steering < 90 )
				Set( TypeLibrary.GetPropertyValue( vehicle, "Steering" ), "DegreesSlow", steering );
		}
		Set( body, "MassOverride", mass );
		Set( body, "MassCenterOverride", new Vector3( layout.Bounds.Center.x, 0, (layout.FrontRadius + layout.RearRadius) / 2 + 6 ) );

		Set( vehicle, "SteeringWheelAxis", layout.SteeringAxis );
		Set( vehicle, "SteeringWheelAngle", SteeringWheelAngle );
	}

	static void FitSeat( GameObject root, VehicleLayout layout )
	{
		if ( root.GetComponent<BaseChair>( true ) is not { } chair ) return;

		var sit = layout.Seat.Position + SitOffset;
		if ( chair.SeatPosition.IsValid() ) chair.SeatPosition.WorldPosition = root.WorldTransform.PointToWorld( sit );
		if ( chair.EyePosition.IsValid() ) chair.EyePosition.WorldPosition = root.WorldTransform.PointToWorld( layout.Seat.Position + EyeOffset );

		var box = layout.Bounds;
		foreach ( var exit in chair.ExitPoints.Where( e => e.IsValid() ) )
		{
			var position = exit.Name switch
			{
				"left" => new Vector3( layout.Seat.Position.x, box.Maxs.y + ExitClearance, box.Mins.z + 8 ),
				"right" => new Vector3( layout.Seat.Position.x, box.Mins.y - ExitClearance, box.Mins.z + 8 ),
				_ => new Vector3( box.Mins.x - ExitClearance, layout.Seat.Position.y, box.Mins.z + 8 ),
			};
			exit.WorldPosition = root.WorldTransform.PointToWorld( position );
		}
	}

	static void FitControls( GameObject root, Model buggy, VehicleLayout layout )
	{
		Transform BuggyRest( string bone ) => buggy is not null && buggy.Bones.HasBone( bone ) ? buggy.Bones.GetBone( bone ).LocalTransform : Transform.Zero;

		void Hold( string target, string bone, Transform rest, Func<Transform, Vector3> where )
		{
			var held = root.GetAllObjects( true ).FirstOrDefault( o => o.Name == target );
			if ( held is null ) return;

			// The target as it sits on the buggy, in the body's space; the same turn, at the car's place for it
			var onBuggy = BuggyRest( bone ).ToWorld( held.LocalTransform );
			held.LocalTransform = rest.ToLocal( new Transform( where( onBuggy ), onBuggy.Rotation ) );
		}

		var wheel = layout.SteeringWheel;
		Hold( "Hand L Position", "steering_wheel", wheel, _ => layout.LeftHand );
		Hold( "Hand R Position", "steering_wheel", wheel, _ => layout.RightHand );

		Hold( "Foot Gas", "pedal_gas", layout.GasPedal, t => layout.GasPedal.Position + (t.Position - BuggyRest( "pedal_gas" ).Position) );
		Hold( "Foot Brake", "pedal_brake", layout.BrakePedal, t => layout.BrakePedal.Position + (t.Position - BuggyRest( "pedal_brake" ).Position) );
		Hold( "Foot Clutch", "pedal_clutch", layout.ClutchPedal, t => layout.ClutchPedal.Position + (t.Position - BuggyRest( "pedal_clutch" ).Position) );

		if ( root.GetAllObjects( true ).FirstOrDefault( o => o.Name == "Hand Horn Position" ) is { } horn )
			horn.WorldPosition = wheel.Position;
	}

	static void FitLights( GameObject root, VehicleLayout layout )
	{
		void Place( string name, Transform at )
		{
			if ( root.GetAllObjects( true ).FirstOrDefault( o => o.Name == name ) is { } light ) light.WorldTransform = root.WorldTransform.ToWorld( at );
		}

		Place( "headlight_l", layout.LeftHeadlight );
		Place( "headlight_r", layout.RightHeadlight );
		Place( "lightbar_l", layout.LeftHeadlight );
		Place( "lightbar_r", layout.RightHeadlight );
		Place( "exhaust", layout.Exhaust );
	}
}
