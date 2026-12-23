using System.Text;
using System.Text.RegularExpressions;

namespace Unity.Bonelab;

/// <summary>
/// Converts register-level HLSL emitted from local DXBC into the width-correct
/// source accepted by s&box's Slang-backed VFX converter.
/// </summary>
internal static class BonelabDxbcHlsl
{
	static readonly Regex TextureDeclaration = new( @"(?m)^\s*(Texture\w+)\s*<\s*float4\s*>\s+t(?<register>\d+)\s*:" );
	static readonly Regex TextureCall = new( @"\b(?<texture>t\d+)\.(?<method>Sample(?:Level|Grad|Bias|CmpLevelZero|Cmp)?|Gather4)\((?<args>[^()]*)\)" );
	static readonly Regex DimensionsCall = new( @"\b(?<texture>t\d+)\.GetDimensions\((?<args>[^()]*)\);" );
	static readonly Regex Assignment = new( @"^(?<indent>\s*)(?<left>.+?)\s*=\s*(?<right>.*?);\s*$" );
	static readonly Regex DestinationMask = new( @"\.([xyzw]+)\s*$" );
	static readonly Regex Swizzle = new( @"(?<value>(?:r\d+|cb\d+\[\d+\]|input\.\w+))\.(?<lanes>[xyzw]{2,4})\b" );
	static readonly Regex VectorConstructor = new( @"\b(?<type>float4|int4|uint4|double4)\((?<args>[^()]*)\)" );
	static readonly Regex RegisterOperand = new( @"^\s*(?<register>r\d+)\.(?<lanes>[xyzw]+)\s*$" );
	static readonly Regex ConstantRegister = new( @"\bcb(?<buffer>\d+)\[(?<register>\d+)\]" );

	public static IReadOnlyDictionary<int, int> TextureSlots( string source )
	{
		var result = new SortedDictionary<int, int>();
		foreach ( Match match in TextureDeclaration.Matches( source ) )
		{
			int dimension = match.Groups[1].Value switch
			{
				"Texture1D" => 1,
				"Texture1DArray" => 5,
				"Texture2D" or "Texture2DMS" => 2,
				"Texture2DArray" or "Texture2DMSArray" => 5,
				"Texture3D" => 3,
				"TextureCube" => 4,
				"TextureCubeArray" => 6,
				_ => 2
			};
			result[Convert.ToInt32( match.Groups["register"].Value )] = dimension;
		}
		return result;
	}

	readonly record struct TextureShape( int Coordinates, int DimensionOutputs );

	public static string FixWidths( string source )
	{
		var textures = new Dictionary<string, TextureShape>( StringComparer.Ordinal );
		foreach ( Match match in TextureDeclaration.Matches( source ) )
		{
			var shape = match.Groups[1].Value switch
			{
				"Texture1D" => new TextureShape( 1, 2 ),
				"Texture1DArray" => new TextureShape( 2, 3 ),
				"Texture2D" => new TextureShape( 2, 3 ),
				"Texture2DArray" => new TextureShape( 3, 4 ),
				"Texture2DMS" => new TextureShape( 2, 2 ),
				"Texture2DMSArray" => new TextureShape( 3, 3 ),
				"Texture3D" => new TextureShape( 3, 4 ),
				"TextureCube" => new TextureShape( 3, 3 ),
				"TextureCubeArray" => new TextureShape( 4, 4 ),
				_ => new TextureShape( 2, 3 )
			};
			textures[$"t{match.Groups["register"].Value}"] = shape;
		}

		var output = new StringBuilder( source.Length );
		var comparisonRegisters = new HashSet<string>( StringComparer.Ordinal );
		string pendingInstruction = null;

		foreach ( var inputLine in source.Replace( "\r\n", "\n" ).Split( '\n' ) )
		{
			var line = FixDimensionsOutputs( inputLine, textures );

			var trimmed = line.TrimStart();
			if ( trimmed.StartsWith( "//", StringComparison.Ordinal ) )
			{
				pendingInstruction = trimmed[2..].Trim();
				output.AppendLine( line );
				continue;
			}

			var op = InstructionName( pendingInstruction );
			var match = Assignment.Match( line );
			if ( !match.Success )
			{
				output.AppendLine( line );
				continue;
			}

			var left = match.Groups["left"].Value;
			var right = match.Groups["right"].Value;
			var lanes = DestinationMask.Match( left );
			int width = lanes.Success ? lanes.Groups[1].Length : 4;

			right = FixTextureCalls( right, textures );
			if ( op == "and" && TryBooleanAnd( right, lanes, comparisonRegisters, out var booleanAnd ) )
				right = booleanAnd;
			else if ( op is not ("dp2" or "dp3" or "dp4" or "dp2add") )
				right = TrimExpression( right, width );

			output.Append( match.Groups["indent"].Value )
				.Append( left ).Append( " = " ).Append( right ).AppendLine( ";" );

			if ( TryRegister( left, out var writtenRegister ) )
			{
				if ( op is "eq" or "ne" or "lt" or "le" or "gt" or "ge" or "ieq" or "ine" or "ilt" or "ige" or "ult" or "uge" )
					comparisonRegisters.Add( writtenRegister );
				else if ( op is not ("and" or "movc") )
					comparisonRegisters.Remove( writtenRegister );
			}

			pendingInstruction = null;
		}

		return output.ToString();
	}

	public static string BakeMaterialRegisters( string source, UnityShaderMaterialConstants constants )
	{
		if ( constants is null || constants.Registers.Count == 0 ) return source;

		source = Regex.Replace( source,
			$@"(?m)^\s*cbuffer\s+UnityCB{constants.BufferIndex}\s*:\s*register\(b{constants.BufferIndex}\)\s*\{{[^}}]*\}}\s*;?\s*$",
			"" );
		return ConstantRegister.Replace( source, match =>
		{
			if ( Convert.ToInt32( match.Groups["buffer"].Value ) != constants.BufferIndex
				|| !constants.Registers.TryGetValue( Convert.ToInt32( match.Groups["register"].Value ), out var value ) )
				return match.Value;

			return $"float4({Literal( value.x )}, {Literal( value.y )}, {Literal( value.z )}, {Literal( value.w )})";
		} );
	}

	static string Literal( float value )
	{
		var number = value.ToString( "R", System.Globalization.CultureInfo.InvariantCulture );
		if ( !number.Contains( '.' ) && !number.Contains( 'E' ) && !number.Contains( 'e' ) )
			number += ".0";
		return number + "f";
	}

	static string InstructionName( string comment )
	{
		if ( string.IsNullOrEmpty( comment ) ) return "";
		int space = comment.IndexOfAny( [' ', '\t', ','] );
		return (space < 0 ? comment : comment[..space]).ToLowerInvariant();
	}

	static string FixTextureCalls( string expression, IReadOnlyDictionary<string, TextureShape> textures )
	{
		return TextureCall.Replace( expression, match =>
		{
			var texture = match.Groups["texture"].Value;
			if ( !textures.TryGetValue( texture, out var shape ) ) return match.Value;

			var args = match.Groups["args"].Value.Split( ',' ).Select( x => x.Trim() ).ToArray();
			int lastCoordinate = match.Groups["method"].Value == "SampleGrad" ? 3 : 1;
			for ( int i = 1; i <= lastCoordinate && i < args.Length; i++ )
				args[i] = TrimSwizzles( args[i], shape.Coordinates );

			return $"{texture}.{match.Groups["method"].Value}({string.Join( ", ", args )})";
		} );
	}

	static string FixDimensionsOutputs( string expression, IReadOnlyDictionary<string, TextureShape> textures )
	{
		return DimensionsCall.Replace( expression, match =>
		{
			var texture = match.Groups["texture"].Value;
			if ( !textures.TryGetValue( texture, out var shape ) ) return match.Value;

			var args = match.Groups["args"].Value.Split( ',' ).Select( x => x.Trim() ).ToArray();
			if ( args.Length <= 1 ) return match.Value;
			var outputs = args.Skip( 1 ).ToArray();
			int count = Math.Min( outputs.Length, shape.DimensionOutputs );
			var call = $"{texture}.GetDimensions({args[0]}, {string.Join( ", ", outputs.Take( count ) )});";
			var unused = string.Concat( outputs.Skip( count ).Select( x => $" {x} = 0;" ) );
			return call + unused;
		} );
	}

	static string TrimExpression( string expression, int width )
	{
		expression = TrimSwizzles( expression, width );
		if ( width >= 4 ) return expression;

		return VectorConstructor.Replace( expression, match =>
		{
			var args = match.Groups["args"].Value.Split( ',' ).Select( x => x.Trim() ).ToArray();
			if ( args.Length <= width ) return match.Value;
			if ( width == 1 ) return args[0];
			var type = match.Groups["type"].Value;
			return $"{type[..^1]}{width}({string.Join( ", ", args.Take( width ) )})";
		} );
	}

	static string TrimSwizzles( string expression, int width ) =>
		Swizzle.Replace( expression, match =>
		{
			var selected = match.Groups["lanes"].Value;
			return selected.Length > width
				? $"{match.Groups["value"].Value}.{selected[..width]}"
				: match.Value;
		} );

	static bool TryBooleanAnd( string expression, Match destination, HashSet<string> comparisons, out string replacement )
	{
		replacement = null;
		var operands = Regex.Match( expression, @"^\s*(?<a>r\d+)\.(?<as>[xyzw]+)\s*&\s*(?<b>r\d+)\.(?<bs>[xyzw]+)\s*$" );
		if ( !operands.Success || !comparisons.Contains( operands.Groups["a"].Value ) || !comparisons.Contains( operands.Groups["b"].Value ) )
			return false;

		var destLanes = destination.Success ? destination.Groups[1].Value : "xyzw";
		var aLanes = operands.Groups["as"].Value;
		var bLanes = operands.Groups["bs"].Value;
		var terms = new string[destLanes.Length];
		for ( int i = 0; i < terms.Length; i++ )
		{
			char a = aLanes[Math.Min( i, aLanes.Length - 1 )];
			char b = bLanes[Math.Min( i, bLanes.Length - 1 )];
			terms[i] = $"({operands.Groups["a"].Value}.{a} != 0 && {operands.Groups["b"].Value}.{b} != 0) ? 1.0 : 0.0";
		}

		replacement = terms.Length == 1 ? terms[0] : $"float{terms.Length}({string.Join( ", ", terms )})";
		return true;
	}

	static bool TryRegister( string left, out string register )
	{
		var match = RegisterOperand.Match( left );
		register = match.Success ? match.Groups["register"].Value : null;
		return match.Success;
	}
}
