namespace Cyberpunk2077;

// A sound, or child cues played either all at once (blend layers, an event's play actions) or one at random.
internal sealed record SoundCue( ResourceLoader Sound, SoundCue[] Children = null, bool Layered = false )
{
	public void Pick( List<ResourceLoader> sounds )
	{
		if ( Sound is not null )
			sounds.Add( Sound );
		else if ( Layered )
			foreach ( var child in Children ) child.Pick( sounds );
		else
			Children[Game.Random.Int( 0, Children.Length - 1 )].Pick( sounds );
	}
}
