using System;
using Sandbox.Rendering;

namespace Source1.Portals;

/// <summary>
/// Portals seen through portals, as Portal's recursive stencil views. Each portal keeps a stack of quads, one per level:
/// the outermost is drawn in the normal view, and each deeper one only in the view rendered by the level above it,
/// where it renders the next view in again from the eye moved through the portal once more. The deepest level has no
/// view and shows static. Backfaces are culled, so a portal can't be seen from behind its partner; for one pair the
/// only portal visible through a portal is itself, which is what each level shows.
/// </summary>
public sealed partial class PortalSurface
{
	/// <summary>Portal's r_portal_stencil_depth.</summary>
	[ConVar( "portal_recursion_depth", ConVarFlags.Saved, Min = 1, Max = 8, Help = "How many portal views deep portals draw through each other, like Portal's r_portal_stencil_depth. 1 draws portals seen through portals as static." )]
	public static int RecursionDepth { get; set; } = 2;

	/// <summary>On every nested level's quad, which the main view leaves out.</summary>
	const string NestedTag = "source1_portal_nested";

	sealed class Level
	{
		public ModelRenderer Renderer;
		public CommandList[] Captures;
		public int Index;
		public CameraComponent Camera;
		/// <summary>This level's own tag; null for the outermost, which has <see cref="Tag"/>.</summary>
		public string Tag;
		public readonly TagSet Exclusions = new();
	}

	readonly List<Level> _levels = [];

	/// <summary>Every nested level's tag, which views leave out but for the one level they should show.</summary>
	static readonly HashSet<string> NestedTags = [];

	static int _nextChain;
	int _chain = -1;

	/// <summary>Keeps <paramref name="count"/> levels, the first being this object's own quad.</summary>
	void SetLevelCount( int count )
	{
		while ( _levels.Count > Math.Max( count, 1 ) || (count == 0 && _levels.Count > 0) )
		{
			var level = _levels[^1];
			_levels.RemoveAt( _levels.Count - 1 );
			if ( level.Camera.IsValid() ) level.Camera.GameObject.Destroy();
			if ( level.Tag is null ) continue;
			NestedTags.Remove( level.Tag );
			if ( level.Renderer.IsValid() ) level.Renderer.GameObject.Destroy();
		}
		if ( count == 0 ) return;

		if ( _chain < 0 ) _chain = _nextChain++ % 100000;
		while ( _levels.Count < count )
		{
			// Not parented to the portal, whose tag every child would carry and every view leaves out.
			var tag = $"source1_portal_{_chain}_{_levels.Count}";
			var go = new GameObject( false, $"{GameObject.Name} level {_levels.Count}" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			go.NetworkMode = NetworkMode.Never;
			go.Tags.Add( NestedTag );
			go.Tags.Add( tag );
			go.WorldTransform = WorldTransform;
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = Quad();
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			go.Enabled = true;
			NestedTags.Add( tag );
			_levels.Add( new Level { Renderer = renderer, Captures = [new( "Portal view" ), new( "Portal view" )], Tag = tag } );
		}
	}
}
