using Sandbox;
using SourceEngine2.Formats;
using System;
using System.Linq;
using System.Collections.Generic;
using KV = System.Collections.Generic.Dictionary<string, object>;
using static SourceEngine2.Base.ParticleData;

namespace SourceEngine2.Base;

sealed partial class ParticleConverter
{
	void ConfigureAppearance( ParticleEffect effect )
	{
		var renderer = renderers.FirstOrDefault();
		var color = data.Items( "m_ConstantColor" );
		effect.ApplyShape = true;
		effect.ApplyColor = true;
		effect.ApplyAlpha = true;
		effect.ApplyRotation = true;
		effect.Lifetime = data.Number( "m_flConstantLifespan", 1 );
		effect.InitialScale = data.Number( "m_flConstantRadius", 1 ) * 2;
		effect.Alpha = color.Length > 3 && color[3] is not null ? Convert.ToSingle( color[3] ) / 255 : 1;
		effect.Gradient = data.Tint( "m_ConstantColor", Color.White );
		effect.Brightness = renderer.Value( "m_flOverbrightFactor", 1 );
		var rgb = renderer.Vector( "m_vecColorScale", Vector3.One );
		effect.Tint = new( rgb.x, rgb.y, rgb.z, renderer.Number( "m_flAlphaScale", 1 ) );
		effect.SheetSequence = renderer.Text( "_class" ) is "C_OP_RenderSprites" or "C_OP_RenderTrails";
		effect.SequenceId = data.Index( "m_nConstantSequenceNumber" );
		effect.SequenceSpeed = renderer.Text( "m_nAnimationType" ) == "ANIMATION_TYPE_MANUAL_FRAMES" ? 0 : renderer.Value( "m_flAnimationRate", 0.1f );
		effect.SequenceTime = 0;
		effect.SnapToFrame = !renderer.Flag( "m_bBlendFramesSeq0", true );
		effect.SequenceFitToLifetime = renderer.Text( "m_nAnimationType" ) == "ANIMATION_TYPE_FIT_LIFETIME";

		foreach ( var op in initializers )
		{
			switch ( op.Text( "_class" ) )
			{
				case "C_INIT_InitFloat":
					SetInitialValue( effect, op );
					break;
				case "C_INIT_ColorLitPerParticle":
				case "C_INIT_RandomColor":
					effect.Gradient = new ParticleGradient
					{
						Type = ParticleGradient.ValueType.Range,
						Evaluation = ParticleGradient.EvaluationType.Particle,
						ConstantA = op.Tint( "m_ColorMin", Color.White ),
						ConstantB = op.Tint( "m_ColorMax", Color.White )
					};
					break;
				case "C_INIT_RandomSequence":
					effect.SequenceId = Sequence( op );
					break;
				case "C_INIT_RandomYawFlip":
					effect.InitialYaw = new ParticleFloat
					{
						Type = ParticleFloat.ValueType.Curve,
						Evaluation = ParticleFloat.EvaluationType.Seed,
						CurveA = new Curve( new Curve.Frame( 0, 0 ) { Mode = Curve.HandleMode.Stepped }, new Curve.Frame( 0.5f, 180 ) )
					};
					break;
			}
		}

		ParticleFloat? opacityScale = null;
		var secondaryAlpha = initializers.LastOrDefault( op => op.Text( "_class" ) == "C_INIT_InitFloat" && op.Index( "m_nOutputField" ) == 16 );
		if ( secondaryAlpha.Input( "m_InputValue" ).Text( "m_nType" ) is "PF_TYPE_LITERAL" or "PF_TYPE_RANDOM_UNIFORM" or "PF_TYPE_RANDOM_BIASED" )
			opacityScale = secondaryAlpha.Value( "m_InputValue", 1 );

		bool decay = false;
		foreach ( var op in operators )
		{
			switch ( op.Text( "_class" ) )
			{
				case "C_OP_Decay":
				case "C_OP_FadeAndKill":
					decay = true;
					break;
				case "C_OP_SetFloat" when op.Input( "m_InputValue" ).Text( "m_nType" ) == "PF_TYPE_PARTICLE_AGE_NORMALIZED":
					var value = op.Value( "m_InputValue" );
					switch ( op.Index( "m_nOutputField", 3 ) )
					{
						case 3:
							if ( op.Text( "m_nSetMethod" ) is null ) effect.InitialScale = 2;
							effect.Scale = value;
							break;
						case 4: effect.Roll = value; break;
						case 7 when op.Text( "m_nSetMethod" ) == "PARTICLE_SET_SCALE_INITIAL_VALUE":
						case 16: opacityScale = value; break;
						case 7: effect.Alpha = value; break;
						case 12: effect.Yaw = value; break;
						case 20: effect.Pitch = value; break;
						case 38: effect.SequenceTime = value; break;
					}
					break;
				case "C_OP_InterpolateRadius":
					var curve = Interpolate( op.Number( "m_flStartScale", 1 ), op.Number( "m_flEndScale", 1 ),
						op.Number( "m_flBias", 0.5f ), op.Flag( "m_bEaseInAndOut" ) );
					curve.TimeRange = new( op.Number( "m_flStartTime" ), op.Number( "m_flEndTime", 1 ) );
					effect.Scale = OverLife( curve );
					break;
				case "C_OP_ColorInterpolate":
					var fade = effect.GameObject.AddComponent<ParticleColorFade>();
					fade.Start = effect.Gradient;
					fade.End = op.Tint( "m_ColorFade", Color.White );
					fade.Interval = new( op.Number( "m_flFadeStartTime" ), op.Number( "m_flFadeEndTime", 1 ) );
					fade.Smooth = op.Flag( "m_bEaseInOut" );
					effect.ApplyColor = false;
					break;
				case "C_OP_Spin":
				case "C_OP_SpinYaw":
					var spin = Range( op.Number( "m_nSpinRateMinDegrees" ), op.Number( "m_nSpinRateDegrees" ) );
					var velocity = effect.AngularVelocity;
					if ( op.Text( "_class" ) == "C_OP_Spin" ) velocity.Z = spin;
					else velocity.Y = spin;
					effect.AngularVelocity = velocity;
					break;
			}
		}
		if ( !decay ) effect.Lifetime = float.MaxValue;
		ConfigureFades( effect, opacityScale );
	}

	static ParticleFloat Sequence( KV op )
	{
		if ( op.ContainsKey( "m_WeightedList" ) )
		{
			// A stepped curve maps one stable random sample to the weighted sprite sequence.
			var choices = op.Entries( "m_WeightedList" ).Where( v => v.Number( "m_flRelativeWeight", 1 ) > 0 ).ToArray();
			if ( choices.Length > 0 )
			{
				float total = choices.Sum( v => v.Number( "m_flRelativeWeight", 1 ) ), weight = 0;
				var frames = new List<Curve.Frame>( choices.Length );
				foreach ( var choice in choices )
				{
					frames.Add( new Curve.Frame( weight / total, choice.Index( "m_nSequence" ) ) { Mode = Curve.HandleMode.Stepped } );
					weight += choice.Number( "m_flRelativeWeight", 1 );
				}
				return new ParticleFloat { Type = ParticleFloat.ValueType.Curve, Evaluation = ParticleFloat.EvaluationType.Seed, CurveA = new Curve( frames ) };
			}
		}
		var min = op.Index( "m_nSequenceMin" );
		var max = op.Index( "m_nSequenceMax" );
		return max <= min ? min : new ParticleFloat( min, MathF.BitDecrement( max + 1f ) );
	}

	static void SetInitialValue( ParticleEffect effect, KV op )
	{
		var input = op.Input( "m_InputValue" );
		if ( input.Text( "m_nType" ) is not ("PF_TYPE_LITERAL" or "PF_TYPE_RANDOM_UNIFORM" or "PF_TYPE_RANDOM_BIASED" or "PF_TYPE_PARTICLE_DETAIL_LEVEL") ) return;
		var field = op.Index( "m_nOutputField", 3 );
		var value = op.Value( "m_InputValue", scale: field == 3 ? 2 : 1 );
		switch ( field )
		{
			case 1: effect.Lifetime = value; break;
			case 3: effect.InitialScale = value; break;
			case 4: effect.InitialRoll = value; break;
			case 5: effect.AngularVelocity = new ParticleVector3 { Z = value }; break;
			case 7: effect.Alpha = value; break;
			case 9: effect.SequenceId = value; break;
			case 12: effect.InitialYaw = value; break;
			case 20: effect.InitialPitch = value; break;
			case 38: effect.SequenceTime = value; break;
		}
	}

	void ConfigureFades( ParticleEffect effect, ParticleFloat? opacityScale )
	{
		var fadeIn = operators.LastOrDefault( op => op.Text( "_class" ) is "C_OP_FadeIn" or "C_OP_FadeInSimple" );
		var fadeOut = operators.LastOrDefault( op => op.Text( "_class" ) is "C_OP_FadeOut" or "C_OP_FadeOutSimple" );
		var kill = operators.LastOrDefault( op => op.Text( "_class" ) == "C_OP_FadeAndKill" );
		if ( fadeIn is null && fadeOut is null && kill is null && opacityScale is null ) return;
		var fade = effect.GameObject.AddComponent<ParticleFade>();
		fade.Opacity = effect.Alpha;
		fade.Scale = opacityScale ?? 1;
		effect.ApplyAlpha = false;
		if ( kill is not null )
		{
			fade.In = kill.Number( "m_flEndFadeInTime", 0.5f );
			fade.Out = 1 - kill.Number( "m_flStartFadeOutTime", 0.5f );
			fade.StartAlpha = kill.Number( "m_flStartAlpha" );
			fade.EndAlpha = kill.Number( "m_flEndAlpha" );
		}
		if ( fadeIn is not null )
		{
			fade.In = fadeIn.Text( "_class" ) == "C_OP_FadeInSimple" ? fadeIn.Number( "m_flFadeInTime", 0.25f ) :
				Range( fadeIn.Number( "m_flFadeInTimeMin", 0.25f ), fadeIn.Number( "m_flFadeInTimeMax", 0.25f ) );
			fade.RelativeIn = fadeIn.Flag( "m_bProportional", true );
		}
		if ( fadeOut is not null )
		{
			fade.Out = fadeOut.Text( "_class" ) == "C_OP_FadeOutSimple" ? fadeOut.Number( "m_flFadeOutTime", 0.25f ) :
				Range( fadeOut.Number( "m_flFadeOutTimeMin", 0.25f ), fadeOut.Number( "m_flFadeOutTimeMax", 0.25f ) );
			fade.RelativeOut = fadeOut.Flag( "m_bProportional", true );
			fade.SmoothOut = fadeOut.Flag( "m_bEaseInAndOut", true );
			fade.Bias = fadeOut.Number( "m_flFadeBias", 0.5f );
		}
	}
}
