using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// AttachBone is the bone of the part's rig that meshes with no skin of their own ride on (a slot's bone, usually "base")
internal sealed record WeaponPart( string Name, RedResourceRef Rig, RedResourceRef Clips, IReadOnlyList<RedResourceRef> Meshes, string AttachBone = null );

// Components are in the appearance's compiledData: an entAnimatedComponent per part (clip sets under animations.gameplay,
// the dual-wield ones marked by variable names) and entSkinnedMeshComponents whose bindName names the part they deform with.
// Melee weapons also hang plain entMeshComponents on a slot of their part, and have several appearances to choose between.
// A bare weapon has no mods slotted, so the components the animation graph shows only for one (a scope's rail) are left out.
internal static class WeaponAppearance
{
	// Some melee appearances only name the "Grip" their meshes are skinned to, which the weapon's entity provides: gripRig stands in for it
	public static IReadOnlyList<WeaponPart> Read( GameMount mount, string path, string appearanceName = null, RedResourceRef gripRig = null )
	{
		var resource = mount.OpenResource( RedResourceRef.FromPath( path ) ) ?? throw new FileNotFoundException( $"{path} isn't in the archives." );
		var appearances = resource.Objects( "appearances" ).ToList();
		var appearance = appearanceName is null ? appearances.FirstOrDefault() : appearances.FirstOrDefault( a => a.String( "name" ) == appearanceName );
		if ( appearance is null ) throw new InvalidDataException( $"{path} has no appearance {appearanceName ?? "at all"}." );

		var data = appearance.Buffer( "compiledData" )?.Data ?? throw new InvalidDataException( $"{path} has no components." );
		var components = RedPackage.Read( data );

		var meshes = components
			.Where( c => c.Type == "entSkinnedMeshComponent" && c.Ref( "mesh" ) is { IsEmpty: false } mesh && !IsShadow( mesh ) && IsDrawn( c ) )
			.GroupBy( c => c.Object( "skinning" )?.String( "bindName" ) ?? "" )
			.ToDictionary( g => g.Key, g => g.Select( c => c.Ref( "mesh" ) ).ToList() );

		var attach = new Dictionary<string, string>( StringComparer.Ordinal );
		foreach ( var slot in components.Where( c => c.Type == "entSlotComponent" ) )
		{
			var part = Parent( slot )?.String( "bindName" );
			if ( part is null ) continue;

			var rigid = components.Where( c => c.Type == "entMeshComponent" && c.Ref( "mesh" ) is { IsEmpty: false } mesh && !IsShadow( mesh ) && IsDrawn( c ) && Parent( c )?.String( "bindName" ) == slot.String( "name" ) );
			foreach ( var mesh in rigid )
			{
				if ( !meshes.TryGetValue( part, out var list ) ) meshes[part] = list = [];
				list.Add( mesh.Ref( "mesh" ) );
				attach.TryAdd( part, Parent( mesh ).String( "slotName" ) is { Length: > 0 } bone ? bone : null );
			}
		}

		var parts = components
			.Where( c => c.Type == "entAnimatedComponent" && c.Ref( "rig" ) is { IsEmpty: false } )
			.Select( c =>
			{
				var name = c.String( "name" ) ?? "";
				var clips = c.Object( "animations" )?.Objects( "gameplay" ).FirstOrDefault( e => e.Array( "variableNames" ).Count == 0 )?.Ref( "animSet" );
				return new WeaponPart( name, c.Ref( "rig" ), clips is { IsEmpty: false } ? clips : null, meshes.GetValueOrDefault( name ) ?? [], attach.GetValueOrDefault( name ) );
			} )
			.ToList();

		if ( gripRig is not null )
		{
			foreach ( var (name, list) in meshes.Where( m => m.Key.Length > 0 && parts.All( p => p.Name != m.Key ) ) )
				parts.Add( new WeaponPart( name, gripRig, null, list, attach.GetValueOrDefault( name ) ) );
		}

		return parts;
	}

	static RedObject Parent( RedObject component ) => component.Object( "parentTransform" );

	// visibleWithScope parts are rails for a scope mod, and an empty chunk mask draws nothing
	static bool IsDrawn( RedObject component ) =>
		component.String( "visibilityAnimationParam" ) != "visibleWithScope" && !(component.Has( "chunkMask" ) && component.Integer( "chunkMask" ) == 0);

	static bool IsShadow( RedResourceRef mesh ) => mesh.Path?.Contains( "_shadow", StringComparison.OrdinalIgnoreCase ) == true;
}
