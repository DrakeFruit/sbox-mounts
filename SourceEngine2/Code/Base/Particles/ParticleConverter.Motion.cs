using Sandbox;
using static SourceEngine2.Base.ParticleData;

namespace SourceEngine2.Base;

sealed partial class ParticleConverter
{
	void ConfigureMotion( GameObject go, ParticleEffect effect )
	{
		foreach ( var op in initializers )
		{
			switch ( op.Text( "_class" ) )
			{
				case "C_INIT_CreateSequentialPathV2":
				case "C_INIT_CreateAlongPath":
					AddPath( op );
					break;
				case "C_INIT_CreateFromParentParticles" when parent?.Effect is not null:
				case "C_INIT_InheritFromParentParticles" when parent?.Effect is not null:
					Inherit( op );
					break;
				case "C_INIT_CreateOnGrid":
					var grid = go.AddComponent<ParticleGrid>();
					grid.Count = new( op.Index( "m_nXCount", 1 ), op.Index( "m_nYCount", 1 ), op.Index( "m_nZCount", 1 ) );
					grid.Spacing = new( op.Number( "m_nXSpacing", 1 ), op.Number( "m_nYSpacing", 1 ), op.Number( "m_nZSpacing", 1 ) );
					grid.Center = op.Flag( "m_bCenter", true );
					break;
				case "C_INIT_PositionPlaceOnGround":
					var placement = go.AddComponent<ParticleGroundPlacement>();
					placement.Distance = op.Number( "m_flMaxTraceLength", 256 );
					placement.Offset = op.Number( "m_flOffset" );
					placement.RadiusOffset = op.Number( "m_flOffsetByRadiusFactor" );
					placement.AlignToNormal = op.Flag( "m_bSetNormal" );
					break;
				case "C_INIT_PositionOffset":
					var offset = go.AddComponent<ParticleOffset>();
					offset.Offset = Range( op.Vector( "m_OffsetMin" ), op.Vector( "m_OffsetMax" ) );
					offset.RelativeSize = op.Flag( "m_bProportional" );
					offset.Local = op.Flag( "m_bLocalCoords" );
					break;
				case "C_INIT_InitialVelocityNoise":
					var noise = go.AddComponent<ParticleVelocityNoise>();
					noise.Minimum = op.Vector( "m_vecOutputMin" );
					noise.Maximum = op.Vector( "m_vecOutputMax" );
					noise.SpatialFrequency = op.Number( "m_flNoiseScaleLoc" );
					noise.TemporalFrequency = op.Number( "m_flNoiseScale", 1 );
					noise.Offset = op.Number( "m_flOffset" );
					break;
				case "C_INIT_VelocityRandom":
					effect.StartVelocity = Range( op.Number( "m_fSpeedMin" ), op.Number( "m_fSpeedMax" ) );
					goto case "C_INIT_CreateWithinSphereTransform";
				case "C_INIT_CreateWithinSphereTransform":
					var min = op.Vector( "m_LocalCoordinateSystemSpeedMin" );
					var max = op.Vector( "m_LocalCoordinateSystemSpeedMax" );
					if ( min != Vector3.Zero || max != Vector3.Zero )
						go.AddComponent<ParticleLocalVelocity>().Velocity = Range( min, max );
					break;
			}
		}

		foreach ( var op in operators )
		{
			switch ( op.Text( "_class" ) )
			{
				case "C_OP_OscillateScalar" when op.Index( "m_nField" ) is 4 or 12 or 20:
					var oscillation = go.AddComponent<ParticleAngularOscillation>();
					oscillation.Rate = Range( op.Number( "m_RateMin" ), op.Number( "m_RateMax" ) );
					oscillation.Frequency = Range( op.Number( "m_FrequencyMin", 1 ), op.Number( "m_FrequencyMax", 1 ) );
					oscillation.RelativeTime = op.Flag( "m_bProportional", true );
					oscillation.Axis = op.Index( "m_nField" ) switch
					{
						4 => new Angles( 0, 0, 1 ),
						12 => new Angles( 0, 1, 0 ),
						_ => new Angles( 1, 0, 0 )
					};
					break;
				case "C_OP_PositionLock":
					effect.LocalSpace = op.Value( "m_flOpStrength", 1 );
					break;
				case "C_OP_BasicMovement":
					effect.ForceDirection = op.Vector( "m_Gravity" );
					effect.ForceSpace = ParticleEffect.SimulationSpace.World;
					effect.Force = !effect.ForceDirection.IsNearlyZero();
					if ( op.Number( "m_fDrag" ) is > 0 and var drag )
						go.AddComponent<ParticleDrag>().Drag = drag;
					break;
				case "C_OP_MaxVelocity":
					var limit = go.AddComponent<ParticleSpeedLimit>();
					limit.Maximum = op.Value( "m_flMaxVelocity" );
					limit.Minimum = op.Value( "m_flMinVelocity" );
					break;
			}
		}

		foreach ( var op in data.Entries( "m_ForceGenerators" ) )
		{
			switch ( op.Text( "_class" ) )
			{
				case "C_OP_LocalAccelerationForce":
					var local = go.AddComponent<ParticleAcceleration>();
					local.Local = true;
					local.Acceleration = op.Vector( "m_vecAccel" );
					break;
				case "C_OP_RandomForce":
					var force = go.AddComponent<ParticleAcceleration>();
					force.Acceleration = Range( op.Vector( "m_MinForce" ), op.Vector( "m_MaxForce" ) );
					break;
				case "C_OP_AttractToControlPoint":
					var attractor = go.AddComponent<ParticleAttractor>();
					attractor.Target = Point( op.Input( "m_TransformInput" ).Index( "m_nControlPoint" ) );
					attractor.Force = op.Value( "m_fForceAmount" );
					break;
				case "C_OP_TwistAroundAxis":
					var vortex = go.AddComponent<ParticleVortex>();
					vortex.Axis = op.Vector( "m_TwistAxis", Vector3.Up );
					vortex.Local = op.Flag( "m_bLocalSpace" );
					vortex.Strength = op.Value( "m_fForceAmount" );
					break;
			}
		}
	}
}
