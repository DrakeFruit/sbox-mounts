using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// window_parallax_interior: rooms behind a window pane, drawn by cyberpunk2077_interior.shader. Lengths in meters.
internal sealed record InteriorDescription
{
	// Atlas of room pictures. Colour is the room in its own light; alpha is how brightly its lamps light it (what's left at night).
	public RedResourceRef Rooms;

	// Optional layers, laid out like Rooms. Furniture is cut out by alpha on a plane part way in, curtains sit just behind the pane.
	public RedResourceRef Furniture;
	public RedResourceRef Curtains;

	// Grime on the pane, once across each room.
	public RedResourceRef Glass;

	// City map tinting every window of a district.
	public RedResourceRef Districts;

	public bool RoomsSrgb = true;
	public bool FurnitureSrgb = true;
	public bool CurtainsSrgb = true;
	public bool GlassSrgb = true;
	public bool DistrictsSrgb = true;

	public Vector3 RoomSize;

	// Start in rooms across (x) and up (y), per-floor width variation in meters (z), per-floor start variation in rooms (w)
	public Vector4 Layout;

	public Vector2 Pictures = Vector2.One;

	// Room depth against camera distance (x), size of the back wall in the picture (y)
	public Vector2 Perspective = new( 1, 0.5f );

	// Reciprocal of the furniture plane's distance in meters
	public float FurnitureNearness = 1;

	// Plane nearness (x), max blind drop (y), per-room variation (z), light blocked (w)
	public Vector4 Blinds = new( 4, 0.4f, 0.5f, 0.9f );

	// Colour and strength of the rooms' light at night
	public Vector3 Emission;

	// Share of rooms left dark at night (x), colour temperature variation of the others (y)
	public Vector2 Lights;

	public IEnumerable<RedResourceRef> Textures()
	{
		RedResourceRef[] maps = [Rooms, Furniture, Curtains, Glass, Districts];
		foreach ( var map in maps )
			if ( map is not null ) yield return map;
	}
}
