using Sandbox;
using Sandbox.Animation;
using Sandbox.Mounting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using KV = System.Collections.Generic.Dictionary<string, object>;

namespace SourceEngine2;

public abstract partial class GameMount
{
	/// <summary>Clip paths authored in a legacy model or one of its referenced animation groups.</summary>
	public IEnumerable<string> GetAnimationClips( string modelPath ) =>
		GetByPath( modelPath ) is ModelAsset model ? model.Animations.Names.Select( name => $"{model.Path}/{name}.anim" ) : [];

	sealed class ModelAsset( Func<string, byte[]> read ) : Asset( read )
	{
		LegacyAnimations animations;
		public LegacyAnimations Animations
		{
			get { lock ( this ) return animations ??= new LegacyAnimations( RelativePath, Read ); }
		}

		protected override ResourceLoader ResolveChild( string name, out ResourceType type )
		{
			type = default;
			bool skeleton = name.Equals( "skeleton.skel", StringComparison.OrdinalIgnoreCase );
			if ( !skeleton && !name.EndsWith( ".anim", StringComparison.OrdinalIgnoreCase ) ) return null;

			var animations = Animations;

			if ( skeleton && animations.HasSkeleton )
			{
				type = ResourceType.AnimationSkeleton;
				return new SkeletonAsset( animations );
			}
			if ( !skeleton && animations.Find( name[..^5] ) is { } clip )
			{
				type = ResourceType.AnimationClip;
				return new ClipAsset( clip );
			}
			return null;
		}
	}

	sealed class SkeletonAsset( LegacyAnimations animations ) : ResourceLoader<GameMount>
	{
		protected override object Load() => animations.CreateSkeleton( Path );
	}

	sealed class ClipAsset( Func<Skeleton, string, Clip> create ) : ResourceLoader<GameMount>
	{
		protected override object Load() => Skeleton.Load( Parent.Path + "/skeleton.skel" ) is { IsError: false } skeleton ? create( skeleton, Path ) : null;
	}
}

// Legacy clips use the owning model's skeleton and the element-to-bone table in its animation group.
sealed class LegacyAnimations
{
	readonly KV skeleton;
	readonly HashSet<string> morphs = new( StringComparer.OrdinalIgnoreCase );
	public IEnumerable<string> Names => clips.Keys;
	readonly Dictionary<string, Func<Skeleton, string, Clip>> clips = new( StringComparer.OrdinalIgnoreCase );
	public bool HasSkeleton => skeleton?.Items( "m_boneName" ).Length > 0;

	public LegacyAnimations( string path, Func<string, byte[]> read )
	{
		if ( read( path ) is not { } bytes ) return;
		var model = CompiledResource.ReadBlock( bytes );
		skeleton = model.GetValueOrDefault( "m_modelSkeleton" ) as KV;
		if ( !HasSkeleton ) return;

		var visited = new HashSet<string>( StringComparer.OrdinalIgnoreCase ) { path };
		AddModel( bytes, model );

		void AddModel( byte[] file, KV data )
		{
			AddGroup( CompiledResource.ReadBlock( file, "AGRP" ), file );
			foreach ( var group in data.Items( "m_refAnimGroups" ).OfType<string>() )
				if ( visited.Add( group ) && read( group ) is { } external ) AddGroup( CompiledResource.ReadBlock( external ), external );

			foreach ( var include in data.Items( "m_refAnimIncludeModels" ).OfType<string>() )
				if ( visited.Add( include ) && read( include ) is { } child ) AddModel( child, CompiledResource.ReadBlock( child ) );
		}

		void AddGroup( KV group, byte[] file )
		{
			if ( group?.GetValueOrDefault( "m_decodeKey" ) is not KV key ) return;
			foreach ( var channel in key.Items( "m_dataChannelArray" ).Cast<KV>() )
				if ( channel.GetValueOrDefault( "m_szVariableName" ) is "data" )
					morphs.UnionWith( channel.Items( "m_szElementNameArray" ).OfType<string>() );

			if ( CompiledResource.ReadBlock( file, "ANIM" ) is { } data )
			{
				foreach ( var anim in data.Items( "m_animArray" ).Cast<KV>() )
					clips.TryAdd( (string)anim["m_name"], (rig, name) => LegacyClip.Create( rig, name, key, data, anim ) );
				var sequences = CompiledResource.ReadBlock( file, "ASEQ" );
				var names = sequences?.Items( "m_localSequenceNameArray" );
				foreach ( var sequence in sequences.Items( "m_localS1SeqDescArray" ).Cast<KV>() )
				{
					var refs = (sequence.GetValueOrDefault( "m_fetch" ) as KV).Items( "m_localReferenceArray" );
					if ( refs.Length == 1 && Convert.ToInt32( refs[0] ) is var index && (uint)index < names.Length && Find( (string)names[index] ) is { } create )
						clips.TryAdd( (string)sequence["m_sName"], create );
				}
			}
			foreach ( var external in group.Items( "m_localHAnimArray" ).OfType<string>().Where( x => x.Length > 0 ) )
			{
				clips.TryAdd( Path.GetFileNameWithoutExtension( external ), (rig, name) =>
				{
					if ( read( external ) is not { } source ) return null;
					var anims = CompiledResource.ReadBlock( source );
					return anims.Items( "m_animArray" ).FirstOrDefault() is KV anim ? LegacyClip.Create( rig, name, key, anims, anim ) : null;
				} );
			}
		}
	}

	public Func<Skeleton, string, Clip> Find( string name ) => clips.GetValueOrDefault( name );

	public Skeleton CreateSkeleton( string path )
	{
		var builder = Skeleton.Builder;
		var names = skeleton.Items( "m_boneName" );
		var parents = skeleton.Items( "m_nParent" );
		var flags = skeleton.Items( "m_nFlag" );
		var parentBones = parents.Select( Convert.ToInt32 ).ToHashSet();
		var positions = skeleton.Items( "m_bonePosParent" );
		var rotations = skeleton.Items( "m_boneRotParent" );
		var scales = skeleton.Items( "m_boneScaleParent" );
		for ( int i = 0; i < names.Length; ++i )
		{
			int parent = Convert.ToInt32( parents[i] );
			// Generated cloth leaves store model-space positions. The model's cloth drivers
			// pose them. Publishing their positions as local animation tracks stretches the mesh.
			const int proceduralCloth = 0x400000 | 0x8;
			if ( parent < 0 && !parentBones.Contains( i ) && i < flags.Length
				&& (Convert.ToInt32( flags[i] ) & proceduralCloth) == proceduralCloth ) continue;
			var p = (object[])positions[i];
			var r = (object[])rotations[i];
			var transform = new Transform( new Vector3( Convert.ToSingle( p[0] ), Convert.ToSingle( p[1] ), Convert.ToSingle( p[2] ) ),
				new Rotation( Convert.ToSingle( r[0] ), Convert.ToSingle( r[1] ), Convert.ToSingle( r[2] ), Convert.ToSingle( r[3] ) ),
				i < scales.Length ? Convert.ToSingle( scales[i] ) : 1 );
			builder.AddBone( (string)names[i], transform, parent < 0 ? null : (string)names[parent] );
		}
		var channels = morphs.Except( names.OfType<string>(), StringComparer.OrdinalIgnoreCase ).Where( x => !string.IsNullOrWhiteSpace( x ) ).ToArray();
		if ( channels.Length > 0 ) builder.AddMorphChannels( channels );
		return builder.Create( path );
	}
}

static class AnimationFields
{
	internal static object[] Items( this KV data, string key ) => data?.GetValueOrDefault( key ) as object[] ?? [];
}
