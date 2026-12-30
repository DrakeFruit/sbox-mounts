using System;
using System.IO;

namespace UnrealEngine2.Formats;

internal sealed class UnrealZone
{
	public Color Ambient { get; }
	public bool DistanceFog { get; }
	public Color FogColor { get; }
	public Vector2 FogRange { get; }

	public UnrealZone( Stream stream, UnrealPackage package, UnrealPackage.Export export )
	{
		byte brightness = 0, hue = 0, saturation = 255;
		float start = 3000, end = 8000;
		bool fogEnabled = false, fogStartSet = false, fogEndSet = false, fogColorSet = false;
		uint bioHigh = 0, bioLow = 0, bioHighFallback = 0, bioLowFallback = 0;
		float bioHighMul = 1, bioLowMul = 1, bioHighMulFallback = 1, bioLowMulFallback = 1, groundRatio = 0.15f;
		bool hasBioHigh = false, hasBioHighFallback = false, hasBioLow = false, hasBioLowFallback = false;
		var fogColor = Color.Black;
		using var reader = new ExportReader( stream, package, export );
		reader.ReadActorHeader( export );
		while ( reader.ReadTag( out var tag ) )
		{
			switch ( tag.Name )
			{
				case "AmbientBrightness": brightness = reader.ReadByte(); break;
				case "AmbientHue": hue = reader.ReadByte(); break;
				case "AmbientSaturation": saturation = reader.ReadByte(); break;
				case "bDistanceFog":
				case "NormalEnableDistanceFog":
					fogEnabled |= tag.BoolValue;
					break;
				case "DistanceFogStart":
					if ( !fogStartSet ) start = reader.ReadSingle();
					fogStartSet = true;
					break;
				case "NormalDistanceFogStart":
					if ( !fogStartSet ) start = reader.ReadSingle();
					break;
				case "DistanceFogEnd":
					if ( !fogEndSet ) end = reader.ReadSingle();
					fogEndSet = true;
					break;
				case "NormalDistanceFogEnd":
					if ( !fogEndSet ) end = reader.ReadSingle();
					break;
				case "DistanceFogColor":
					if ( !fogColorSet )
					{
						fogColor = Color32.FromRgb( reader.ReadUInt32() ).ToColor( srgb: true );
						fogColorSet = true;
					}
					break;
				case "NormalDistanceFogColor":
					if ( !fogColorSet ) fogColor = Color32.FromRgb( reader.ReadUInt32() ).ToColor( srgb: true );
					break;
				case "CurrentAmbientColorHigh": bioHigh = reader.ReadUInt32(); hasBioHigh = true; break;
				case "NormalPressureAmbientColorHigh": bioHighFallback = reader.ReadUInt32(); hasBioHighFallback = true; break;
				case "CurrentAmbientColorLow": bioLow = reader.ReadUInt32(); hasBioLow = true; break;
				case "NormalPressureAmbientColorLow": bioLowFallback = reader.ReadUInt32(); hasBioLowFallback = true; break;
				case "CurrentAmbientColorHighMultiplier": bioHighMul = reader.ReadSingle(); break;
				case "NormalPressureAmbientColorHighMultiplier": bioHighMulFallback = reader.ReadSingle(); break;
				case "CurrentAmbientColorLowMultiplier": bioLowMul = reader.ReadSingle(); break;
				case "NormalPressureAmbientColorLowMultiplier": bioLowMulFallback = reader.ReadSingle(); break;
				case "CurrentAmbientXGroundRatio": groundRatio = reader.ReadSingle(); break;
				case "NormalPressureAmbientXGroundRatio": groundRatio = reader.ReadSingle(); break;
			}
			stream.Position = tag.End;
		}

		if ( hasBioHigh || hasBioHighFallback )
		{
			uint highRaw = hasBioHigh ? bioHigh : bioHighFallback;
			uint lowRaw = hasBioLow ? bioLow : ( hasBioLowFallback ? bioLowFallback : 0 );
			float highMul = hasBioHigh ? bioHighMul : bioHighMulFallback;
			float lowMul = hasBioLow ? bioLowMul : ( hasBioLowFallback ? bioLowMulFallback : 1f );
			var high = Color32.FromRgb( highRaw ).ToColor( srgb: true );
			var low = Color32.FromRgb( lowRaw ).ToColor( srgb: true );
			float lowWeight = Math.Clamp( groundRatio, 0f, 1f );
			// The engine evaluates the two-colour gradient per normal; use the wall-weighted average for the global scene ambient.
			Ambient = new Color(
				( high.r * ( 1f - lowWeight ) + low.r * lowWeight ) * highMul * 0.5f,
				( high.g * ( 1f - lowWeight ) + low.g * lowWeight ) * highMul * 0.5f,
				( high.b * ( 1f - lowWeight ) + low.b * lowWeight ) * highMul * 0.5f );
		}
		else Ambient = LightColor( hue, saturation, brightness );

		DistanceFog = fogEnabled;
		FogColor = fogColor;
		FogRange = new( start, end );
	}

	// Unreal interpolates between three primaries, with 255 saturation giving white.
	static Color LightColor( byte hue, byte saturation, byte brightness )
	{
		var rgb = hue switch
		{
			< 86 => new Vector3( 85 - hue, hue, 0 ) / 85f,
			< 171 => new Vector3( 0, 170 - hue, hue - 85 ) / 85f,
			_ => new Vector3( (hue - 170) / 85f, 0, (255 - hue) / 84f )
		};
		float value = brightness * (1.4f / 255f);
		float intensity = Math.Min( 1, 0.7f * value / (0.01f + MathF.Sqrt( value )) );
		rgb = Vector3.Lerp( rgb, Vector3.One, saturation / 255f ) * intensity;
		return new Color( rgb.x, rgb.y, rgb.z );
	}
}
