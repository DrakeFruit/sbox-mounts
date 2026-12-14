namespace Cyberpunk2077;

// The game's hip-fire crosshair, measured at 1080p and scaled to the screen
internal static class WeaponCrosshair
{
	static readonly Color Cyan = new( 0.6f, 0.91f, 0.93f );
	static readonly Color Shadow = new( 0, 0.2f, 0.22f, 0.9f );

	const float TickGap = 32;
	const float DashGap = 44;

	const float Dot = 4;
	const float TickWidth = 3;
	const float TickLength = 12;
	const float DashLength = 32;
	const float DashThickness = 3;

	const float ShadowOffset = 2;

	public static void Draw( Painter painter, Vector2 center, float opacity, bool dotOnly = false )
	{
		if ( opacity <= 0 ) return;

		var scale = painter.Bounds.Height / 1080;
		const float tick = TickGap + TickLength / 2;
		const float dash = DashGap + DashLength / 2;

		// stackalloc rather than a collection expression: a span collection expression emits a compiler-generated
		// inline array type that hotload can't swap, which keeps every replaced assembly loaded
		Span<Rect> bars = stackalloc Rect[]
		{
			Bar( center, 0, 0, Dot, Dot, scale ),
			Bar( center, 0, -tick, TickWidth, TickLength, scale ),
			Bar( center, 0, tick, TickWidth, TickLength, scale ),
			Bar( center, -dash, 0, DashLength, DashThickness, scale ),
			Bar( center, dash, 0, DashLength, DashThickness, scale ),
		};

		if ( dotOnly ) bars = bars[..1];

		using var scope = painter.Scope();
		painter.Opacity *= opacity;
		painter.Stroke = Stroke.None;

		foreach ( var bar in bars )
			painter.RectShadow( bar, Round( bar ), Shadow, 0, 0, Vector2.One * ShadowOffset * scale, false );

		painter.Fill = Cyan;
		foreach ( var bar in bars )
			painter.Rect( bar, Round( bar ) );
	}

	static float Round( Rect bar ) => MathF.Min( bar.Width, bar.Height ) / 2;

	static Rect Bar( Vector2 center, float x, float y, float width, float height, float scale )
	{
		var size = new Vector2( width, height ) * scale;
		return new Rect( center + new Vector2( x, y ) * scale - size / 2, size ).SnapToGrid();
	}
}
