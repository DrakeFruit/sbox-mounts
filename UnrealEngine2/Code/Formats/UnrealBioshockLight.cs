using System.IO;

namespace UnrealEngine2.Formats;

internal readonly record struct UnrealBioshockLight( Vector3 Location, Rotation Rotation, Color Color, float Brightness,
	float Radius, float Cone, float Width, int Effect, bool Enabled, bool CastsShadows )
{
	public static UnrealBioshockLight Read( Stream stream, UnrealPackage package, UnrealPackage.Export export )
	{
		var location = Vector3.Zero;
		var rotation = Rotation.Identity;
		uint color = 0xffffffff;
		float brightness = 0.35f, radius = 1024f, width = 255f, cone = 128f;
		int effect = 0, type = 1;
		bool shadows = false;
		using var reader = new ExportReader( stream, package, export );
		reader.ReadActorHeader( export );
		while ( reader.ReadTag( out var tag ) )
		{
			switch ( tag.Name )
			{
				case "Location": location = reader.ReadVector(); break;
				case "Rotation": rotation = reader.ReadRotator().ToRotation(); break;
				case "LightColor": color = reader.ReadUInt32(); break;
				case "LightBrightness": brightness = reader.ReadSingle(); break;
				case "LightRadius": radius = reader.ReadSingle(); break;
				case "LightCone": cone = reader.ReadByte(); break;
				case "LightWidth": width = reader.ReadSingle(); break;
				case "LightEffect": effect = reader.ReadByte(); break;
				case "LightType": type = reader.ReadByte(); break;
				case "bCastsShadowMapShadows": shadows = tag.BoolValue; break;
			}
			stream.Position = tag.End;
		}
		var tint = new Color( ((color >> 16) & 255) / 255f, ((color >> 8) & 255) / 255f, (color & 255) / 255f, 1f );
		return new( location, rotation, tint, brightness, radius, cone, width, effect, type != 0, shadows );
	}
}
