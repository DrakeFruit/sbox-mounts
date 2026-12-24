using System.Text;

namespace NTT;

internal sealed class NTTMaterialLoader( NTTArchive archive, NTTArchive.Asset asset ) : ResourceLoader<SkywalkerMount>
{
	static readonly Texture FlatNormal = Texture.Create( 1, 1, ImageFormat.RGBA8888 )
		.WithName( "ntt_flat_normal" )
		.WithData( new byte[] { 128, 128, 255, 255 } )
		.WithStaticUsage()
		.Finish();

	protected override object Load()
	{
		if ( !NTTMaterial.TryRead( archive.Read( asset ), out var materialData ) )
			return Material.Load( "materials/default.vmat" );

		var material = Material.Create( Path, "shaders/standard.shader" );
		material.Set( "Packing", 1 );
		material.SetFeature( "F_PAINT_VERTEX_COLORS", 1 );
		material.Set( "g_tColor", LoadTexture( materialData.AlbedoTexture ) ?? Texture.White );
		material.Set( "g_tNormal", LoadTexture( materialData.NormalTexture ) ?? FlatNormal );
		return material;
	}

	Texture LoadTexture( string textureName )
	{
		if ( string.IsNullOrWhiteSpace( textureName ) ) return null;

		string path = NTTResourcePath.FromName( textureName );
		var texture = Texture.Load( $"mount://{Host.Ident}/{path}.vtex" );
		return texture is { IsError: false } ? texture : null;
	}
}

internal readonly record struct NTTMaterialData( string AlbedoTexture, string NormalTexture );

internal static class NTTMaterial
{
	public static bool TryRead( byte[] bytes, out NTTMaterialData result )
	{
		result = default;
		string text = Encoding.UTF8.GetString( bytes );
		int xmlStart = text.IndexOf( "<materialInstance", StringComparison.Ordinal );
		if ( xmlStart < 0 ) return false;
		int xmlEnd = text.IndexOf( "</materialInstance>", xmlStart, StringComparison.Ordinal );
		if ( xmlEnd < 0 ) return false;
		xmlEnd += "</materialInstance>".Length;
		string graph = text[xmlStart..xmlEnd];

		var nodes = ReadNodes( graph );
		string standardName = nodes
			.Where( x => x.Value.Shader == "StandardMaterial" )
			.Select( x => x.Key )
			.FirstOrDefault();
		if ( standardName is null ) return false;

		string albedo = null;
		string normal = null;
		int cursor = 0;
		while ( cursor < graph.Length )
		{
			int linkStart = graph.IndexOf( "<link", cursor, StringComparison.Ordinal );
			if ( linkStart < 0 ) break;
			int linkEnd = graph.IndexOf( '>', linkStart );
			if ( linkEnd < 0 ) break;
			string tag = graph[linkStart..(linkEnd + 1)];
			cursor = linkEnd + 1;
			if ( ReadAttribute( tag, "nodeTo" ) != standardName ) continue;

			string socket = ReadAttribute( tag, "socketTo" );
			if ( socket is not ( "Albedo" or "Normal" ) )
				continue;

			string sourceName = ReadAttribute( tag, "nodeFrom" );
			if ( sourceName is null || !nodes.TryGetValue( sourceName, out var source ) || source.Shader != "sampleTexture2D" )
				continue;

			string texture = source.Texture;
			if ( string.IsNullOrWhiteSpace( texture ) ) continue;

			if ( socket == "Albedo" ) albedo = texture;
			else normal = texture;
		}

		result = new( albedo, normal );
		return true;
	}

	static Dictionary<string, Node> ReadNodes( string graph )
	{
		var nodes = new Dictionary<string, Node>( StringComparer.Ordinal );
		int cursor = 0;
		while ( cursor < graph.Length )
		{
			int nodeStart = graph.IndexOf( "<shaderNodeInstance", cursor, StringComparison.Ordinal );
			if ( nodeStart < 0 ) break;
			int tagEnd = graph.IndexOf( '>', nodeStart );
			if ( tagEnd < 0 ) break;

			string tag = graph[nodeStart..(tagEnd + 1)];
			string name = ReadAttribute( tag, "name" );
			string shader = ReadAttribute( tag, "shaderNodeRef" );
			cursor = tagEnd + 1;
			if ( string.IsNullOrWhiteSpace( name ) || string.IsNullOrWhiteSpace( shader ) )
				continue;

			string texture = null;
			if ( !tag.TrimEnd().EndsWith( "/>", StringComparison.Ordinal ) )
			{
				int close = graph.IndexOf( "</shaderNodeInstance>", cursor, StringComparison.Ordinal );
				if ( close < 0 ) break;
				string body = graph[cursor..close];
				texture = ReadUserTexture( body );
				cursor = close + "</shaderNodeInstance>".Length;
			}

			nodes[name] = new( shader, texture );
		}

		return nodes;
	}

	static string ReadUserTexture( string body )
	{
		int cursor = 0;
		while ( cursor < body.Length )
		{
			int tagStart = body.IndexOf( "<userParam", cursor, StringComparison.Ordinal );
			if ( tagStart < 0 ) return null;
			int tagEnd = body.IndexOf( '>', tagStart );
			if ( tagEnd < 0 ) return null;
			string tag = body[tagStart..(tagEnd + 1)];
			cursor = tagEnd + 1;
			if ( ReadAttribute( tag, "name" ) != "tex" ) continue;
			return ReadAttribute( tag, "value" );
		}

		return null;
	}

	static string ReadAttribute( string tag, string name )
	{
		int cursor = 0;
		while ( cursor < tag.Length )
		{
			int start = tag.IndexOf( name, cursor, StringComparison.Ordinal );
			if ( start < 0 ) return null;
			cursor = start + name.Length;

			if ( start > 0 && !char.IsWhiteSpace( tag[start - 1] ) )
				continue;
			while ( cursor < tag.Length && char.IsWhiteSpace( tag[cursor] ) ) cursor++;
			if ( cursor >= tag.Length || tag[cursor] != '=' ) continue;
			cursor++;
			while ( cursor < tag.Length && char.IsWhiteSpace( tag[cursor] ) ) cursor++;
			if ( cursor >= tag.Length || tag[cursor] is not ( '"' or '\'' ) ) return null;

			char quote = tag[cursor++];
			int end = tag.IndexOf( quote, cursor );
			if ( end < 0 ) return null;
			return Unescape( tag[cursor..end] );
		}

		return null;
	}

	static string Unescape( string value ) => value
		.Replace( "&quot;", "\"" )
		.Replace( "&apos;", "'" )
		.Replace( "&lt;", "<" )
		.Replace( "&gt;", ">" )
		.Replace( "&amp;", "&" );

	readonly record struct Node( string Shader, string Texture );
}

internal static class NTTResourcePath
{
	public static string FromName( string name )
	{
		string path = name.Replace( '\\', '/' ).TrimStart( '/' );
		if ( path.StartsWith( "assets/", StringComparison.OrdinalIgnoreCase ) )
			path = path["assets/".Length..];
		return Path.ChangeExtension( path, null ).TrimEnd( '/' );
	}

	public static string WithoutDx11Suffix( string path ) =>
		path.EndsWith( "_dx11", StringComparison.OrdinalIgnoreCase ) ? path[..^"_dx11".Length] : null;
}
