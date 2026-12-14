using Cyberpunk2077.Red;
using System.Collections.Concurrent;

namespace Cyberpunk2077;

// Parameters of a material after following its baseMaterial chain (.mi -> .mi -> .mt/.remt): instance values
// override their bases, template defaults come last.
internal sealed class MaterialParameters
{
	const int MaxChainDepth = 32;

	// Materials share long chains (hair profiles, decal libraries), so each link is parsed once
	static readonly ConcurrentDictionary<ulong, MaterialParameters> Resolved = new();

	static readonly MaterialParameters Empty = new( null, new( StringComparer.OrdinalIgnoreCase ), new( StringComparer.OrdinalIgnoreCase ) );

	public string Template { get; }

	readonly Dictionary<string, object> _instanceValues;
	readonly Dictionary<string, object> _templateDefaults;

	MaterialParameters( string template, Dictionary<string, object> instanceValues, Dictionary<string, object> templateDefaults )
	{
		Template = template;
		_instanceValues = instanceValues;
		_templateDefaults = templateDefaults;
	}

	public string TemplateName => Template is null ? "" : System.IO.Path.GetFileNameWithoutExtension( Template.Replace( '\\', '/' ) );

	public object this[string key] => _instanceValues.TryGetValue( key, out var value ) ? value : _templateDefaults.GetValueOrDefault( key );

	public bool IsSet( string key ) => _instanceValues.ContainsKey( key );

	// Materials name maps the game doesn't ship (hundreds of proxies an emissive mask); taken at their word they'd draw
	// a blank white map, glowing all over. Those read as the template default instead but still count as set.
	public MaterialParameters Shipped( GameMount mount )
	{
		var defaults = Shipped( mount, _templateDefaults, null );
		var values = Shipped( mount, _instanceValues, defaults );
		return values == _instanceValues && defaults == _templateDefaults ? this : new MaterialParameters( Template, values, defaults );
	}

	static Dictionary<string, object> Shipped( GameMount mount, Dictionary<string, object> values, Dictionary<string, object> fallback )
	{
		Dictionary<string, object> shipped = null;
		foreach ( var (key, value) in values )
		{
			if ( value is not RedResourceRef { IsEmpty: false } resource || mount.Exists( resource ) ) continue;

			shipped ??= new( values, StringComparer.OrdinalIgnoreCase );
			if ( fallback is null ) shipped.Remove( key );
			else shipped[key] = fallback.GetValueOrDefault( key );
		}

		return shipped ?? values;
	}

	public RedResourceRef Ref( params string[] keys )
	{
		foreach ( var key in keys )
			if ( this[key] is RedResourceRef { IsEmpty: false } texture ) return texture;

		return null;
	}

	public float? Float( string key ) => this[key] switch
	{
		float value => value,
		double value => (float)value,
		_ => null,
	};

	public Vector3? Color( string key ) => this[key] switch
	{
		RedObject { Type: "Color" } color => RedColor.ToLinear( color ),
		Vector3 value => value,
		_ => null,
	};

	public Vector4? Vector( string key ) => this[key] is RedObject { Type: "Vector4" or "Vector3" } vector
		? new Vector4( vector.Float( "X" ), vector.Float( "Y" ), vector.Float( "Z" ), vector.Float( "W" ) )
		: null;

	public static MaterialParameters Resolve( GameMount mount, RedResourceRef resource ) => Resolve( mount, resource, 0 );

	public static MaterialParameters Resolve( GameMount mount, RedObject material ) => Resolve( mount, material, null, 0 );

	public static void ClearCache() => Resolved.Clear();

	static MaterialParameters Resolve( GameMount mount, RedResourceRef resource, int depth )
	{
		if ( resource is null || resource.IsEmpty ) return Empty;
		if ( Resolved.TryGetValue( resource.Hash, out var cached ) ) return cached;

		var root = mount.OpenCr2w( resource )?.Root;
		var resolved = root is null ? Empty : Resolve( mount, root, resource, depth );
		return Resolved.GetOrAdd( resource.Hash, resolved );
	}

	static MaterialParameters Resolve( GameMount mount, RedObject material, RedResourceRef resource, int depth )
	{
		if ( depth > MaxChainDepth ) throw new InvalidDataException( $"Material chain through {resource} is too deep or circular." );

		if ( material.Type == "CMaterialInstance" )
		{
			var parent = Resolve( mount, material.Ref( "baseMaterial" ), depth + 1 );
			var values = new Dictionary<string, object>( parent._instanceValues, StringComparer.OrdinalIgnoreCase );

			foreach ( var pair in material.Objects( "values" ) )
			{
				if ( pair.String( "key" ) is { Length: > 0 } key && pair["value"] is RedVariant variant )
					values[key] = variant.Value;
			}

			return new MaterialParameters( parent.Template, values, parent._templateDefaults );
		}

		var defaults = new Dictionary<string, object>( StringComparer.OrdinalIgnoreCase );
		foreach ( var stage in material.Array( "parameters" ) )
		{
			if ( stage is not IReadOnlyList<object> parameters ) continue;

			foreach ( var parameter in parameters.OfType<RedObject>() )
			{
				if ( parameter.String( "parameterName" ) is not { Length: > 0 } name || defaults.ContainsKey( name ) ) continue;
				if ( DefaultValue( parameter ) is { } value ) defaults[name] = value;
			}
		}

		return new MaterialParameters( resource?.Path?.ToLowerInvariant(), new( StringComparer.OrdinalIgnoreCase ), defaults );
	}

	// A Color's channels are each omitted when 0, so an EmissiveColor without any is black: an emissive mask alone
	// doesn't glow until an instance colours it.
	static object DefaultValue( RedObject parameter ) => parameter.Type switch
	{
		"CMaterialParameterTexture" or "CMaterialParameterTextureArray" or "CMaterialParameterDynamicTexture" => parameter.Ref( "texture" ),
		"CMaterialParameterColor" => (object)parameter.Object( "color" ) ?? (parameter.String( "parameterName" ) == "EmissiveColor" ? Vector3.Zero : null),
		"CMaterialParameterVector" => parameter.Object( "vector" ),
		"CMaterialParameterScalar" => parameter.Float( "scalar" ),
		"CMaterialParameterMultilayerSetup" => parameter.Ref( "setup" ),
		"CMaterialParameterMultilayerMask" => parameter.Ref( "mask" ),
		"CMaterialParameterHairParameters" => parameter.Ref( "hairProfile" ),
		_ => null,
	};
}

// RED Color structs: 8-bit sRGB channels, each omitted when 0
internal static class RedColor
{
	public static Vector3 ToLinear( RedObject color ) => new(
		ToLinear( color.Integer( "Red" ) ),
		ToLinear( color.Integer( "Green" ) ),
		ToLinear( color.Integer( "Blue" ) ) );

	public static float ToLinear( long channel )
	{
		var c = Math.Clamp( channel, 0, 255 ) / 255f;
		return c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );
	}
}
