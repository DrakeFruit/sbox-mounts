using Sandbox;
using Sandbox.Rendering;
using System;
using System.IO;
using UnrealEngine2.Formats;

namespace UnrealEngine2.Base;

public abstract partial class GameMount
{
	sealed partial class LevelScene
	{
		void AddBioshockEnvironment( Stream stream, UnrealLevel level, GameObject world )
		{
			var ambientSum = Vector3.Zero;
			int ambientCount = 0;
			UnrealZone fogZone = null;
			foreach ( int id in level.Actors )
			{
				if ( id == 0 ) continue;
				var actor = package.Exports[id - 1];
				var type = package.ClassName( actor );
				if ( type is not ("ZoneInfo" or "LevelInfo") ) continue;
				var zone = new UnrealZone( stream, package, actor );
				var c = zone.Ambient;
				if ( c.r > 0 || c.g > 0 || c.b > 0 )
				{
					ambientSum += new Vector3( c.r, c.g, c.b );
					ambientCount++;
				}
				if ( fogZone is null && zone.DistanceFog && zone.FogRange.y > zone.FogRange.x ) fogZone = zone;
			}
			if ( ambientCount > 0 )
			{
				var average = ambientSum / ambientCount;
				world.AddComponent<AmbientLight>().Color = new Color( average.x, average.y, average.z );
			}
			if ( fogZone is not null )
			{
				var fog = world.AddComponent<Fog>();
				fog.Mode = FogMode.Distance;
				fog.DistanceMetric = FogDistanceMetric.ViewDepth;
				fog.DistanceRange = fogZone.FogRange * Host.UnitsToInches;
				fog.ColorSource = FogColorSource.Constant;
				fog.Color = fogZone.FogColor;
				fog.SunLightingEnabled = false;
			}
		}

		void AddBioshockLight( Stream stream, UnrealPackage.Export actor, GameObject world )
		{
			var data = UnrealBioshockLight.Read( stream, package, actor );
			if ( !data.Enabled || data.Brightness <= 0 ) return;
			var obj = new GameObject( true, package.Names[actor.Object.Name] ) { Parent = world, IsStatic = true };
			obj.LocalPosition = ToEngine( data.Location ) * Host.UnitsToInches;
			obj.LocalRotation = data.Rotation;
			float radiusUnits = data.Radius > 0 ? data.Radius : 1024f;
			if ( data.Effect is 2 or 3 )
			{
				var spot = obj.AddComponent<SpotLight>();
				spot.LightColor = data.Color;
				spot.Intensity = data.Brightness;
				spot.Radius = Math.Max( 1f, radiusUnits * Host.UnitsToInches );
				float halfAngle;
				if ( data.Effect == 3 && data.Width > 0 )
					halfAngle = Math.Clamp( MathF.Atan2( data.Width * 0.5f, radiusUnits ) * 180f / MathF.PI, 5f, 80f );
				else
					halfAngle = Math.Clamp( MathF.Acos( Math.Clamp( 1f - data.Cone / 255f, -1f, 1f ) ) * 180f / MathF.PI, 1f, 89f );
				spot.ConeOuter = halfAngle;
				spot.ConeInner = halfAngle * 0.65f;
				spot.Shadows = data.CastsShadows;
			}
			else if ( data.Effect == 1 )
			{
				var sun = obj.AddComponent<DirectionalLight>();
				sun.LightColor = data.Color;
				sun.Intensity = data.Brightness;
				sun.Shadows = data.CastsShadows;
			}
			else
			{
				var point = obj.AddComponent<PointLight>();
				point.LightColor = data.Color;
				point.Intensity = data.Brightness;
				point.Radius = Math.Max( 1f, radiusUnits * Host.UnitsToInches );
				point.Shadows = data.CastsShadows;
			}
		}
	}
}
