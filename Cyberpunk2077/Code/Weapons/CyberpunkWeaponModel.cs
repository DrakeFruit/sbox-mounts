namespace Cyberpunk2077;

// Plays a weapon's baked sequences for the events the engine posts to its weapon model. The first-person view model is
// driven by the holder's movement too; the world model, which other players and the holder in third person see, only plays
// the weapon's own motion. Weapons lack some sequences (see WeaponSequence), which are then left out.
[Hide]
public abstract class CyberpunkWeaponModel : BaseWeaponModel
{
	enum Gait { Still, Walk, Jog, Airborne }

	// Keeps speeds hovering at a threshold from flicking between loops
	const float GaitSettleTime = 0.12f;

	// A transition missed during a one-shot still plays if the one-shot ends this soon after
	const float TransitionGrace = 0.25f;

	// Inches a second across the ground
	const float StillSpeed = 40;

	HashSet<string> _sequences = [];
	string _queuedTransition;
	float _lastTime;
	TimeSince _sinceDeploy;
	TimeSince _sinceQueued;
	Gait _pendingGait;
	TimeSince _sincePendingGait;
	Gait _gait;
	IReadOnlyDictionary<string, (float Time, string Event)[]> _sounds;

	internal CyberpunkWeaponBase Weapon { get; set; }

	internal bool IsWorldModel { get; set; }

	protected string CurrentSequence { get; private set; }

	protected bool IsLooping { get; private set; }

	// Whether the weapon's sights are up, for weapons with any
	protected virtual bool Sighted => false;

	// What the weapon is doing that a sequence ending mustn't cut short
	protected virtual bool IsBusy => false;

	// A stance the holder's pace doesn't change, such as blocking
	protected virtual bool HoldsPose => false;

	string Loop
	{
		get
		{
			var loop = Sighted
				? _gait is Gait.Still or Gait.Airborne ? "aim_idle" : "aim_walk"
				: _gait switch { Gait.Walk => "walk", Gait.Jog => "jog", Gait.Airborne => "fall", _ => "idle" };

			return Has( loop ) ? loop : Sighted ? "aim_idle" : "idle";
		}
	}

	// The holder sees the weapon in first person only through the view model
	protected bool HeardByHolder => !IsWorldModel && Weapon.Owner is not { ThirdPerson: true };

	protected bool Has( string sequence ) => _sequences.Contains( sequence );

	protected string Pick( string sequence, string fallback ) => Has( sequence ) ? sequence : Has( fallback ) ? fallback : null;

	protected override void OnStart()
	{
		_sounds = WeaponCatalog.SequenceSounds( Weapon.Definition );
		_sequences = Renderer.Model?.AnimationNames.ToHashSet( StringComparer.Ordinal ) ?? [];
		OnModelStart();
		OnDeploy();
	}

	protected virtual void OnModelStart()
	{
	}

	public override void OnDeploy()
	{
		if ( CurrentSequence is "deploy" or "deploy_first" && _sinceDeploy < 0.1f ) return;

		// The view model is the one the holder watches deploy, with the longer first draw
		var first = !IsWorldModel && Weapon.FirstDeploy;
		if ( !IsWorldModel ) Weapon.FirstDeploy = false;

		if ( Play( first ? Pick( "deploy_first", "deploy" ) : "deploy" ) ) _sinceDeploy = 0;
		else Play( Loop, loop: true );
	}

	protected override void OnUpdate()
	{
		if ( !Weapon.IsValid() || !Renderer.IsValid() || Renderer.SceneModel is null || CurrentSequence is null ) return;

		PlaySounds();

		if ( !IsWorldModel )
		{
			UpdateView();
			UpdateGait();
		}

		if ( !IsLooping && Renderer.Sequence.IsFinished && !IsBusy ) Settle();
	}

	// Per frame, for the view model: what the weapon's own state changes about its sequences
	protected virtual void UpdateView()
	{
	}

	// The holder hears the view model's sounds unspatialized; everyone else hears the world model's where it is
	void PlaySounds()
	{
		var time = Renderer.Sequence.Time;
		var listens = IsWorldModel ? Weapon.IsProxy || Weapon.Owner is { ThirdPerson: true } : HeardByHolder;

		if ( listens && _sounds?.GetValueOrDefault( CurrentSequence ) is { } sounds )
		{
			var from = time < _lastTime ? -1 : _lastTime;
			foreach ( var (at, name) in sounds )
			{
				if ( at > from && at <= time )
					WeaponSounds.Play( name, IsWorldModel ? WorldPosition : null, 0.6f );
			}
		}

		_lastTime = time;
	}

	void UpdateGait()
	{
		var gait = CurrentGait();
		if ( gait != _pendingGait )
		{
			_pendingGait = gait;
			_sincePendingGait = 0;
		}

		if ( gait == _gait || _sincePendingGait < GaitSettleTime ) return;

		var was = _gait;
		_gait = gait;
		if ( HoldsPose ) return;

		var transition = TransitionTo( was, gait );
		if ( IsLooping ) Play( transition ?? Loop, loop: transition is null, blend: true );
		else if ( transition is null ) return;
		else if ( IsInterruptible( CurrentSequence ) ) Play( transition, blend: true );
		else
		{
			// Mid-reload or the like: the loop for the new gait starts when that ends, and a jump or landing still shows if it's recent
			_queuedTransition = transition;
			_sinceQueued = 0;
		}
	}

	// The one-shot that carries the arms into a jump or out of it, if the weapon has one
	string TransitionTo( Gait was, Gait gait )
	{
		if ( Sighted ) return null;

		var sequence = gait == Gait.Airborne ? "jump" : was == Gait.Airborne ? "land" : null;
		return sequence is not null && Has( sequence ) ? sequence : null;
	}

	// Walking is the sandbox's crouch, jogging its walk, and running looks like jogging
	Gait CurrentGait()
	{
		if ( Weapon.Owner is not { } owner ) return Gait.Still;
		if ( owner.IsAirborne && !owner.IsClimbing && !owner.IsSwimming ) return Gait.Airborne;

		var speed = owner.Velocity.WithZ( 0 ).Length;
		if ( speed < StillSpeed ) return Gait.Still;
		return speed > (owner.DuckedSpeed + owner.WalkSpeed) / 2 ? Gait.Jog : Gait.Walk;
	}

	// One-shots the arms' own movement may cut short
	protected virtual bool IsInterruptible( string sequence ) => sequence is "jump" or "land";

	// How fast a one-shot plays: the game's pace, or faster where the weapon's timers follow
	protected virtual float OneShotRate( string sequence ) => CyberpunkWeapon.ActionSpeed;

	protected void Settle()
	{
		var queued = _queuedTransition;
		_queuedTransition = null;
		if ( queued is not null && _sinceQueued < TransitionGrace && Play( queued, blend: true ) ) return;

		Resume();
	}

	// Where the arms go when a one-shot ends
	protected virtual void Resume() => PlayLoop();

	// False if the weapon has no such sequence, and the current one plays on
	protected bool Play( string sequence, bool loop = false, bool blend = false, float from = 0 )
	{
		if ( sequence is null || !Has( sequence ) || !Renderer.IsValid() ) return false;

		CurrentSequence = sequence;
		IsLooping = loop;
		_lastTime = -1;
		Renderer.Sequence.Blending = blend;
		Renderer.Sequence.Looping = loop;
		Renderer.PlaybackRate = loop ? 1 : OneShotRate( sequence );
		Renderer.Sequence.Name = sequence;
		Renderer.Sequence.TimeNormalized = from;

		// A switch only blends out of a sequence that was playing with blending on, so turn it back on for the next one
		Renderer.Sequence.Blending = true;
		return true;
	}

	// The loop for the holder's pace, as the one-shots that follow settle back into
	protected bool PlayLoop() => Play( Loop, loop: true, blend: true );
}
