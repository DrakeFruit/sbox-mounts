using Sandbox;
using Sandbox.Animation;
using Sandbox.Mounting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace SourceEngine2;

public abstract partial class GameMount
{
	/// <summary>Clip paths authored in a legacy model or one of its referenced animation groups.</summary>
	public IEnumerable<string> GetAnimationClips( string modelPath ) =>
		GetByPath( modelPath ) is ModelAsset model ? model.Animations.Names.Select( name => $"{model.Path}/{name}.anim" ) : [];

	sealed class ModelAsset( Content content, string file ) : ResourceLoader<GameMount>
	{
		Material ResolveMaterial( string path ) => Host.FindMaterial( RelativePath, path ) is { } uri ? Material.Load( uri ) : null;

		protected override object Load() => content.Read( file ) is { } bytes
			? Model.FromVmdl( Path, bytes, content.ReadDependency, ResolveMaterial ) : null;

		LegacyAnimations animations;
		public LegacyAnimations Animations
		{
			get { lock ( this ) return animations ??= new LegacyAnimations( RelativePath, content.ReadDependency ); }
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
