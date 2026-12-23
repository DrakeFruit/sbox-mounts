using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using DXDecompiler;
using DXDecompiler.Chunks.Common;
using DXDecompiler.Decompiler;

namespace Unity.Bonelab;

/// <summary>
/// Rebuilds a shader from the owner-installed Unity Shader object. DXBC bytes and the
/// generated source are inputs to the engine's client-local runtime cache only.
/// </summary>
internal static class BonelabRuntimeShader
{
	public static async Task<BonelabCompiledShader> CompileAsync( ObjectRef shaderRef, MaterialData materialData )
	{
		if ( shaderRef.IsNull || shaderRef.Class != ClassId.Shader )
			return null;

		try
		{
			var data = UnityShaderBlob.Read( shaderRef );
			var pixel = SelectPixelProgram( data );
			if ( pixel is null )
			{
				Log.Warning( $"[BONELAB] Local shader '{shaderRef.Name}' has no usable pixel DXBC program." );
				return null;
			}

			var source = BuildSurfaceSource( data, materialData, pixel );
			var hash = Convert.ToHexString( SHA256.HashData( Encoding.UTF8.GetBytes( source ) ) )[..16].ToLowerInvariant();
			var compiled = await Shader.CompileAsync( $"bonelab/runtime/{hash}", source );
			return compiled is null ? null : new BonelabCompiledShader( compiled, data.TextureProperties() );
		}
		catch ( ShaderCompileException e )
		{
			Log.Warning( $"[BONELAB] Runtime shader recompile failed for '{shaderRef.Name}': {string.Join( "; ", e.Errors )}" );
			return null;
		}
		catch ( Exception e )
		{
			Log.Warning( $"[BONELAB] Could not rebuild installed shader '{shaderRef.Name}': {e.Message}" );
			return null;
		}
	}

	static byte[] SelectPixelProgram( UnityShaderBlob data )
	{
		foreach ( var program in data.ExtractDxbcPrograms() )
		{
			if ( program.Platform != data.Platforms.FirstOrDefault() ) continue;
			try
			{
				var container = BytecodeContainer.Parse( program.Bytecode );
				if ( container.Version?.ProgramType == ProgramType.PixelShader )
					return program.Bytecode;
			}
			catch
			{
				// Other malformed or non-DXBC blobs are skipped until a pixel program is found.
			}
		}
		return null;
	}

	static string BuildSurfaceSource( UnityShaderBlob data, MaterialData materialData, byte[] pixel )
	{
		var pixelSource = BonelabDxbcHlsl.FixWidths( OldHLSLDecompiler.Decompile( pixel ) );
		var textureBindings = TextureBindings( pixelSource, data.TextureProperties() );
		if ( textureBindings.Count == 0 )
			throw new NotSupportedException( "The local shader has no material texture registers to bind." );

		pixelSource = BonelabDxbcHlsl.BakeMaterialRegisters( pixelSource, data.MaterialRegisters( materialData ) );

		int functionStart = pixelSource.IndexOf( "ShaderOutput MainPS(", StringComparison.Ordinal );
		int openBrace = functionStart >= 0 ? pixelSource.IndexOf( '{', functionStart ) : -1;
		int closeBrace = openBrace >= 0 ? MatchingBrace( pixelSource, openBrace ) : -1;
		if ( openBrace < 0 || closeBrace < 0 )
			throw new InvalidDataException( "Could not find the pixel entry point in the generated HLSL." );

		var body = pixelSource[(openBrace + 1)..closeBrace];
		body = body.Replace( "ShaderOutput output;", "" );
		body = body.Replace( "return output;", "" );
		body = Regex.Replace( body, @"\binput\.texcoord(\d+)", "v_texcoord$1" );
		body = body.Replace( "input.sv_position0", "i.ScreenPosition" );
		body = RewriteTextureCalls( body, textureBindings );
		body = RewriteConstants( body );
		// Guard box-projection divisions; a zero component otherwise yields NaN near grazing angles.
		body = Regex.Replace( body, @"(?m)^(\s*r\d+\.xyz)\s*=\s*(r\d+\.xyz)\s*/\s*(r\d+\.xyz);",
			"$1 = $2 / (abs($3) < 1e-6 ? float3(1e-6, 1e-6, 1e-6) : $3);" );
		// Unity's probe/SH lighting inputs are unavailable here and can become non-finite,
		// poisoning the valid cubemap emission. Keep the holowall's emission contribution.
		body = Regex.Replace( body, @"r0\.xyz = r0\.xyz \+ r1\.xyz;", "r0.xyz = r1.xyz;" );

		var fields = new StringBuilder();
		foreach ( var property in data.TextureProperties() )
		{
			if ( !textureBindings.Values.Contains( property.Name, StringComparer.Ordinal ) ) continue;
			bool cube = property.Dimension == 4;
			if ( cube || property.Name == "_EmissionMask" ) fields.Append( "[Srgb] " );
			fields.AppendLine( cube ? $"\tTextureCube {property.Name};" : $"\tTexture2D {property.Name};" );
		}

		return $$"""
import sbox.surface.v1;

public struct BonelabHoloWallVaryings
{
	public float4 Color : COLOR0;
}

struct ShaderOutput
{
	float4 sv_target0;
}

[Stream( Stream.Color )]
public struct BonelabRuntimeHoloWall : ISurface
{
	typealias Varyings = BonelabHoloWallVaryings;

	[Feature, TwoSided] bool RenderBackfaces;

{{fields}}
	public void Evaluate( SurfaceInput<BonelabHoloWallVaryings> i, inout SurfaceOutput o )
	{
		float3 uWorldUnity = float3( -i.Position.y, i.Position.z, i.Position.x ) / 39.37;
		float3 uCameraUnity = float3( -i.Camera.y, i.Camera.z, i.Camera.x ) / 39.37;
		float3 uNormalUnity = normalize( float3( -i.Normal.y, i.Normal.z, i.Normal.x ) );
		float3 uTangentUnity = float3( -i.TangentU.y, i.TangentU.z, i.TangentU.x );
		float3 uBitangentUnity = float3( -i.TangentV.y, i.TangentV.z, i.TangentV.x );
		float3 uLightDirection = normalize( float3( i.SunDirection.y, -i.SunDirection.x, -i.SunDirection.z ) );

		float4 v_texcoord0 = float4( 0, 0, 0, 0 );
		float4 v_texcoord1 = float4( 0, 0, 0, 0 );
		float4 v_texcoord2 = float4( 0, 0, 0, 0 );
		float4 v_texcoord3 = float4( uNormalUnity, uWorldUnity.x );
		float4 v_texcoord4 = float4( uTangentUnity, uWorldUnity.y );
		float4 v_texcoord5 = float4( uBitangentUnity, uWorldUnity.z );
		float4 v_texcoord7 = float4( i.Uv2, 0, 0 );
		float4 v_texcoord8 = float4( i.Uv, 0, 0 );
		ShaderOutput output = (ShaderOutput)0;
{{body}}
		o.Albedo = output.sv_target0.rgb;
		o.Opacity = 1;
		o.Unlit = true;
	}
}
""";
	}

	static Dictionary<int, string> TextureBindings( string source, IReadOnlyList<UnityShaderTextureProperty> properties )
	{
		var result = new Dictionary<int, string>();
		var next2D = 0;
		var nextCube = 0;
		var cubeCandidates = properties.Where( p => p.Dimension == 4 ).ToArray();
		var twoDCandidates = properties.Where( p => p.Dimension == 2 ).ToArray();
		foreach ( var (register, dimension) in BonelabDxbcHlsl.TextureSlots( source ) )
		{
			if ( dimension == 4 )
			{
				// Unity built-in probe cubes (t4/t5 here) have no material property.
				// Sampling the material cubemap for those too renders extra sky copies.
				if ( nextCube < cubeCandidates.Length ) result[register] = cubeCandidates[nextCube++].Name;
				continue;
			}
			if ( dimension != 2 ) continue;
			if ( twoDCandidates.Length == 0 ) continue;
			result[register] = twoDCandidates[Math.Min( next2D++, twoDCandidates.Length - 1 )].Name;
		}
		return result;
	}

	static string RewriteTextureCalls( string body, IReadOnlyDictionary<int, string> bindings )
	{
		return Regex.Replace( body,
			@"\bt(?<register>\d+)\.(?<method>SampleGrad|SampleLevel|Sample)\(\s*s\d+\s*,\s*(?<args>[^()]*)\)",
			match =>
			{
				if ( !bindings.TryGetValue( Convert.ToInt32( match.Groups["register"].Value ), out var property ) )
					return "float4(0, 0, 0, 0)";
				return $"i.{match.Groups["method"].Value}( {property}, {match.Groups["args"].Value} )";
			} );
	}

	static string RewriteConstants( string body )
	{
		body = Regex.Replace( body, @"\bcb0\[(?<index>\d+)\]", match => match.Groups["index"].Value switch
		{
			"5" => "float4( uLightDirection, 0.0 )",
			"6" => "float4( i.SunColor, 0.0 )",
			"7" => "float4( 0.0, 0.0, 0.0, 0.0 )",
			"15" => "float4( i.Time, 0.0, 0.0, 0.0 )",
			"16" => "float4( uCameraUnity, 1.0 )",
			"124" => "float4( 1.0, 0.0, 0.0, 0.0 )",
			"125" => "float4( 0.0, 1.0, 0.0, 0.0 )",
			_ => "float4( 0.0, 0.0, 0.0, 0.0 )"
		} );
		return Regex.Replace( body, @"\bcb1\[(?<index>\d+)\]", match => match.Groups["index"].Value switch
		{
			"11" or "14" or "15" => "float4( 1.0, 1.0, 1.0, 1.0 )",
			"17" => "float4( 100000.0, 100000.0, 100000.0, 1.0 )",
			"18" => "float4( -100000.0, -100000.0, -100000.0, 1.0 )",
			_ => "float4( 0.0, 0.0, 0.0, 0.0 )"
		} );
	}

	static int MatchingBrace( string source, int open )
	{
		int depth = 0;
		for ( int i = open; i < source.Length; i++ )
		{
			if ( source[i] == '{' ) depth++;
			else if ( source[i] == '}' && --depth == 0 ) return i;
		}
		return -1;
	}
}

internal sealed record BonelabCompiledShader( Shader Shader, IReadOnlyList<UnityShaderTextureProperty> TextureProperties );
