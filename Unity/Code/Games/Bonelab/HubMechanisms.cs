namespace Unity.Bonelab;

/// <summary>A free-sliding BONELAB sliding door (the Hub's pry-open elevator doors). E pries it open; it can also be pulled by physics.</summary>
public sealed class MapPryDoor : Component, Component.IPressable
{
	[Property, Hide] public float AxisSign { get; set; } = 1f;
	[Property, Hide] public float RestTarget { get; set; }
	[Property, Hide] public int LogicIndex { get; set; } = -1;

	SliderJoint _joint;
	Rigidbody _body;

	public bool IsOpen
	{
		get
		{
			if ( _joint is null || !_joint.IsValid() ) return false;
			float mid = (MathF.Abs( _joint.MinLength ) + MathF.Abs( _joint.MaxLength )) * 0.25f;
			return MathF.Abs( _joint.TargetPosition ) > mid;
		}
	}

	protected override void OnStart() => Resolve();

	void Resolve()
	{
		_joint ??= GetComponentInChildren<SliderJoint>( true );
		_body ??= Components.Get<Rigidbody>( true ) ?? Components.GetInParent<Rigidbody>( true );
		if ( _joint is null || _body is null ) return;
		_joint.Motor = SliderJoint.MotorMode.Disabled;
		_joint.Friction = 0f;
		if ( MathF.Abs( AxisSign ) < 0.01f ) AxisSign = 1f;
	}

	/// <summary>
	/// BONELAB's elevator door leaves slide in a chain: an outer leaf rides its frame slider and the inner leaf rides
	/// the outer leaf. Prying any leaf opens the whole door group by driving the outer leaves outward and keeping the
	/// inner leaves at their authored offset.
	/// </summary>
	public void PryOpen()
	{
		Resolve();
		if ( _joint is null || _body is null || !_body.IsValid() ) return;
		var pos = GameObject.WorldPosition;
		var group = Scene.GetAll<MapPryDoor>()
			.Where( p => p is not null && p.IsValid() && MathF.Abs( p.GameObject.WorldPosition.x - pos.x ) < 6f
				&& MathF.Abs( p.GameObject.WorldPosition.z - pos.z ) < 6f
				&& MathF.Abs( p.GameObject.WorldPosition.y - pos.y ) < 45f ).ToList();
		var center = Vector3.Zero;
		foreach ( var leaf in group ) center += leaf.GameObject.WorldPosition;
		center /= MathF.Max( group.Count, 1 );
		foreach ( var leaf in group )
		{
			leaf.Resolve();
			if ( leaf._joint is null || leaf._body is null ) continue;
			var axis = leaf._joint.WorldRotation.Forward.Normal;
			var limit = MathF.Max( MathF.Abs( leaf._joint.MinLength ), MathF.Abs( leaf._joint.MaxLength ) );
			var anchorParent = leaf._joint.Body?.Parent;
			bool isOuter = anchorParent is null || anchorParent.Components.Get<MapPryDoor>( true ) is null;
			float target;
			if ( isOuter )
			{
				var away = leaf.GameObject.WorldPosition - center;
				float dot = Vector3.Dot( away, axis );
				float sign = dot >= 0f ? 1f : -1f;
				target = -sign * limit;
			}
			else
			{
				target = leaf.RestTarget;
			}
			leaf._joint.Motor = SliderJoint.MotorMode.TargetPosition;
			leaf._joint.Frequency = 1.5f;
			leaf._joint.DampingRatio = 1.0f;
			leaf._joint.TargetPosition = target;
			leaf._body.Sleeping = false;
		}
	}

	public void CloseDoor()
	{
		Resolve();
		foreach ( var leaf in Scene.GetAll<MapPryDoor>() )
		{
			if ( leaf is null || !leaf.IsValid() ) continue;
			var pos = GameObject.WorldPosition;
			var lp = leaf.GameObject.WorldPosition;
			if ( MathF.Abs( lp.x - pos.x ) > 6f || MathF.Abs( lp.z - pos.z ) > 6f || MathF.Abs( lp.y - pos.y ) > 45f ) continue;
			leaf.Resolve();
			if ( leaf._joint is null ) continue;
			leaf._joint.Motor = SliderJoint.MotorMode.TargetPosition;
			leaf._joint.Frequency = 1.5f;
			leaf._joint.DampingRatio = 1.0f;
			leaf._joint.TargetPosition = leaf.RestTarget;
			if ( leaf._body is not null && leaf._body.IsValid() ) leaf._body.Sleeping = false;
		}
	}

	public void FreeDoor()
	{
		if ( _joint is null || !_joint.IsValid() ) return;
		_joint.Motor = SliderJoint.MotorMode.Disabled;
	}

	bool Component.IPressable.CanPress( Component.IPressable.Event e ) => true;

	bool Component.IPressable.Press( Component.IPressable.Event e )
	{
		PryOpen();
		return true;
	}

	Component.IPressable.Tooltip? Component.IPressable.GetTooltip( Component.IPressable.Event e ) =>
		new( "Pry door", "open_in_full", "Pry open", true );
}

/// <summary>One leaf of a BONELAB blast door pair (Quarantine gate).</summary>
public sealed class MapBlastDoorLeaf : Component
{
	[Property, Hide] public int GroupId { get; set; }
	[Property, Hide] public float ClosedTarget { get; set; }
	[Property, Hide] public float OpenTarget { get; set; }

	internal SliderJoint Joint { get; private set; }
	internal Rigidbody Body { get; private set; }

	protected override void OnStart() => Resolve();

	void Resolve()
	{
		Joint ??= GetComponentInChildren<SliderJoint>( true );
		Body ??= Components.Get<Rigidbody>( true ) ?? Components.GetInParent<Rigidbody>( true );
		if ( Joint is null ) return;
		// The authored pose is the closed door; the slider's zero target is the open pose.
		if ( Joint.Motor == SliderJoint.MotorMode.Disabled )
		{
			Joint.Friction = 50f;
		}
	}

	public void Open()
	{
		Resolve();
		if ( Joint is null ) return;
		Joint.Motor = SliderJoint.MotorMode.TargetPosition;
		Joint.Friction = 0f;
		Joint.Frequency = 1.4f;
		Joint.DampingRatio = 1.3f;
		Joint.TargetPosition = OpenTarget;
		if ( Body is not null && Body.IsValid() ) Body.Sleeping = false;
	}

	public void Close()
	{
		Resolve();
		if ( Joint is not null ) Joint.Motor = SliderJoint.MotorMode.Disabled;
	}
}

/// <summary>Opens a giant blast-door pair once when one of the Skip buttons beside it is pressed.</summary>
public sealed class MapBlastDoor : Component
{
	[Property, Hide] public int GroupId { get; set; }
	[Property, Hide] public Vector3 Center { get; set; }
	[Property, Hide] public float ButtonRadius { get; set; } = 260f;

	bool _opened;
	readonly List<(MapButton Button, bool WasPressed)> _buttons = [];
	List<MapBlastDoorLeaf> _leaves = [];

	public bool Opened => _opened;

	protected override void OnStart() => Resolve();

	void Resolve()
	{
		_leaves = Scene.GetAll<MapBlastDoorLeaf>().Where( l => l is not null && l.IsValid() && l.GroupId == GroupId ).ToList();
		_buttons.Clear();
		foreach ( var button in Scene.GetAll<MapButton>() )
		{
			if ( button is null || !button.IsValid() ) continue;
			if ( (button.GameObject.WorldPosition - Center).Length <= ButtonRadius )
				_buttons.Add( (button, false) );
		}
		Log.Info( $"[BONELAB] Blast door {GroupId}: leaves={_leaves.Count} buttons={_buttons.Count} center={Center:F0}" );
	}

	public void OpenOnce()
	{
		if ( _opened ) return;
		_opened = true;
		foreach ( var leaf in _leaves ) leaf.Open();
	}

	protected override void OnUpdate()
	{
		if ( _opened || _leaves.Count == 0 ) return;
		for ( int i = 0; i < _buttons.Count; i++ )
		{
			var (button, was) = _buttons[i];
			if ( button is null || !button.IsValid() ) continue;
			bool pressed = button.LogicallyPressed;
			if ( pressed && !was )
			{
				Log.Info( $"[BONELAB] Blast door {GroupId} opened by button {button.GameObject.Name}" );
				OpenOnce();
				return;
			}
			_buttons[i] = (button, pressed);
		}
	}
}

/// <summary>Drives a BONELAB CartMultiStop (multi-floor elevator) between its authored floor transforms.</summary>
public sealed class MapCartMultiStop : Component
{
	[Property, Hide] public string FloorTargets { get; set; } = "";
	[Property, Hide] public float MaxSpeedUnits { get; set; } = 1f;
	[Property, Hide] public int LogicIndex { get; set; } = -1;

	SliderJoint _joint;
	Rigidbody _body;
	float _maxSpeed;
	float[] _targets = [];
	float _target;
	float _current;
	float _speed;
	int _floor;
	int _applied;
	bool _seeded;

	public int Floor => _floor;
	public float CurrentTarget => _target;
	public float CurrentPosition => _current;

	protected override void OnStart() => Resolve();

	void Resolve()
	{
		_joint ??= GetComponentInChildren<SliderJoint>( true );
		_body ??= Components.Get<Rigidbody>( true ) ?? Components.GetInParent<Rigidbody>( true );
		_maxSpeed = Math.Clamp( MaxSpeedUnits, 0.1f, 20f ) * Space.Scale;
		if ( _targets.Length == 0 )
		{
			_targets = FloorTargets.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries )
				.Select( s => float.TryParse( s, System.Globalization.CultureInfo.InvariantCulture, out var f ) ? f : 0f ).ToArray();
		}
		if ( _joint is null ) return;
		_joint.Motor = SliderJoint.MotorMode.TargetPosition;
		_joint.Frequency = 5f;
		_joint.DampingRatio = 1.4f;
		if ( !_seeded )
		{
			_current = _joint.TargetPosition;
			_target = _current;
			_applied = (int)MathF.Round( _current );
			_floor = 0;
			_seeded = true;
		}
		_joint.TargetPosition = _current;
	}

	public void Go( int floor )
	{
		if ( _targets.Length == 0 ) Resolve();
		if ( _targets.Length == 0 ) return;
		_floor = Math.Clamp( floor, 0, _targets.Length - 1 );
		_target = _targets[_floor];
	}

	public void GoForward() => Go( _floor + 1 );
	public void GoBackward() => Go( _floor - 1 );
	public void ResetElevator() => Go( 0 );
	public void Go() => GoForward();

	public void HandleCall( string method, int arg )
	{
		switch ( method )
		{
			case "Go":
				if ( arg >= 0 ) Go( arg );
				else Go();
				break;
			case "GoForward": GoForward(); break;
			case "GoBackward": GoBackward(); break;
			case "Reset": ResetElevator(); break;
		}
	}

	protected override void OnUpdate()
	{
		if ( _joint is null || !_joint.IsValid() ) return;
		float dt = MathF.Min( Time.Delta, 0.05f );
		float diff = _target - _current;
		if ( MathF.Abs( diff ) > 0.02f )
		{
			_speed = MathF.Min( _speed + _maxSpeed * 2f * dt, _maxSpeed );
			float step = _speed * dt;
			_current = MathF.Abs( diff ) <= step ? _target : _current + MathF.Sign( diff ) * step;
			if ( _body is not null && _body.IsValid() ) _body.Sleeping = false;
		}
		else
		{
			_current = _target;
			_speed = 0f;
		}
		int rounded = (int)MathF.Round( _current );
		if ( rounded != _applied || MathF.Abs( _joint.TargetPosition - _current ) > 0.01f )
		{
			_joint.TargetPosition = _current;
			_applied = rounded;
		}
	}
}
