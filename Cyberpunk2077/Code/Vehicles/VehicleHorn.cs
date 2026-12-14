namespace Cyberpunk2077;

public sealed class VehicleHorn : Component
{
	[Property] public string EventName { get; set; }

	Component _vehicleSounds;
	readonly List<SoundHandle> _playing = [];
	bool _wasDown;

	protected override void OnUpdate()
	{
		if ( Application.IsDedicatedServer ) return;

		_vehicleSounds ??= Components.GetAll( FindMode.EverythingInSelf ).FirstOrDefault( c => c.GetType().Name == "VehicleSounds" );
		var down = _vehicleSounds is not null && TypeLibrary.GetPropertyValue( _vehicleSounds, "HornDown" ) is true;
		if ( down == _wasDown ) return;
		_wasDown = down;

		Stop();
		if ( !down || string.IsNullOrEmpty( EventName ) || Sandbox.Mounting.Directory.Get( GameMount.MountIdent ) is not GameMount mount || !mount.SoundEvents.TryGetValue( EventName, out var cue ) ) return;

		var sounds = new List<ResourceLoader>();
		cue.Pick( sounds );
		foreach ( var sound in sounds )
		{
			if ( SoundFile.Load( sound.Path ) is not { } file ) continue;
			var handle = Sound.PlayFile( file, 1 );
			if ( !handle.IsValid() ) continue;
			handle.Position = WorldPosition;
			handle.Parent = GameObject;
			handle.FollowParent = true;
			_playing.Add( handle );
		}
	}

	protected override void OnDestroy() => Stop();

	void Stop()
	{
		foreach ( var handle in _playing ) handle.Stop( 0.1f );
		_playing.Clear();
	}
}
