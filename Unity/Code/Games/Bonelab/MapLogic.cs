using System.Globalization;
using System.Text;

namespace Unity.Bonelab;

/// <summary>
/// Restores the gameplay wiring that BONELAB maps carry as serialized scripts: VoidLogic buttons and event adapters,
/// and Cart elevators. The scripts themselves aren't present here, so the small part of their behaviour that maps rely
/// on (button displacement, toggles, edge events and cart movement) is rebuilt on top of real physics bodies.
/// </summary>
internal static class MapLogic
{
	internal sealed class ParsedConnection
	{
		public ObjectRef Ref;
		public int Node = -1;
		public bool Inline;
		public float Power;
	}

	internal sealed class EventCall
	{
		public ObjectRef Target;
		public int CartIndex = -1;
		public int DoorIndex = -1;
		public int CartMultiIndex = -1;
		public string Method;
		public int Arg;
	}

	internal sealed class EdgeDetectorData
	{
		public float HighThreshold = 0.95f;
		public float LowThreshold = 0.05f;
		public int Behavior = 2; // TriggerBehavior.OnRisingEdge
		public float MaxRepeatRate = 60f;

		bool wasHigh;
		bool wasLow = true;
		float nextTick;

		public bool Tick( float value, float now )
		{
			bool crossedHigh = false, crossedLow = false;
			if ( !wasHigh && value >= HighThreshold )
			{
				wasHigh = true;
				wasLow = false;
				crossedHigh = true;
			}
			else if ( wasHigh && value <= LowThreshold )
			{
				wasHigh = false;
				wasLow = true;
				crossedLow = true;
			}

			bool result = Behavior switch
			{
				1 => value >= HighThreshold, // OnValue
				2 => crossedHigh,            // OnRisingEdge
				3 => crossedLow,             // OnFallingEdge
				4 => crossedHigh || crossedLow,
				_ => false
			};
			if ( result )
			{
				if ( now < nextTick ) return false;
				nextTick = now + (MaxRepeatRate > 0 ? 1f / MaxRepeatRate : 0f);
			}
			return result;
		}
	}

	internal abstract class LogicNode
	{
		public int Id;
		public ObjectRef Ref;
		public List<ParsedConnection> Connections = [];
		public float Value;
		public int Frame = -1;

		public abstract void Evaluate( MapLogicRunner runner );

		protected static float Input( MapLogicRunner runner, LogicNode node, int index )
		{
			if ( index < 0 || index >= node.Connections.Count ) return 0;
			return runner.Input( node.Connections[index] );
		}
	}

	internal sealed class PowerNode : LogicNode
	{
		public float Constant = 1;
		public override void Evaluate( MapLogicRunner runner ) => Value = Constant;
	}

	internal sealed class ButtonLogicNode : LogicNode
	{
		public int ButtonIndex = -1;

		public override void Evaluate( MapLogicRunner runner )
		{
			var button = runner.GetButton( ButtonIndex );
			if ( button is null || !button.LogicallyPressed )
			{
				Value = 0;
				return;
			}
			Value = Connections.Count > 0 ? Input( runner, this, 0 ) : 1f;
		}
	}

	internal sealed class ToggleLogicNode : LogicNode
	{
		public EdgeDetectorData SetDetector = new();
		public EdgeDetectorData ResetDetector = new();
		public bool State;

		public override void Evaluate( MapLogicRunner runner )
		{
			float power = Input( runner, this, 0 );
			float setValue = Input( runner, this, 1 );
			float resetValue = Input( runner, this, 2 );
			float now = Time.Now;
			bool setFired = SetDetector.Tick( setValue, now );
			bool resetFired = ResetDetector.Tick( resetValue, now );
			if ( !State )
			{
				if ( setFired ) State = true;
			}
			else if ( resetFired )
			{
				State = false;
			}
			Value = State ? power : 0f;
		}
	}

	internal sealed class EventAdapterNode : LogicNode
	{
		public float LowThreshold = 0.05f;
		public float HighThreshold = 0.95f;
		public List<EventCall> Updated = [];
		public List<EventCall> Rose = [];
		public List<EventCall> Held = [];
		public List<EventCall> Fell = [];
		public List<EventCall> RoseOneShot = [];

		float priorValue;
		bool isHigh;
		bool hasBeenHigh;

		void Fire( MapLogicRunner runner, List<EventCall> calls )
		{
			foreach ( var call in calls )
				runner.ExecuteCall( call );
		}

		public override void Evaluate( MapLogicRunner runner )
		{
			float value = Input( runner, this, 0 );
			if ( value != priorValue )
			{
				priorValue = value;
				Fire( runner, Updated );
			}

			if ( !isHigh && value >= HighThreshold )
			{
				isHigh = true;
				Fire( runner, Rose );
				if ( !hasBeenHigh )
				{
					hasBeenHigh = true;
					Fire( runner, RoseOneShot );
				}
			}
			else if ( isHigh && value <= LowThreshold )
			{
				isHigh = false;
				Fire( runner, Fell );
			}
		}
	}

	internal sealed class XorLogicNode : LogicNode
	{
		public override void Evaluate( MapLogicRunner runner )
		{
			bool result = false;
			for ( int i = 0; i < Connections.Count; i++ )
				result ^= Input( runner, this, i ) >= 0.5f;
			Value = result ? 1f : 0f;
		}
	}

	internal sealed class LinearJointNode : LogicNode
	{
		public int SliderIndex = -1;

		public override void Evaluate( MapLogicRunner runner )
		{
			float value = Input( runner, this, 0 );
			runner.GetSlider( SliderIndex )?.SetInput( value );
		}
	}

	/// <summary>VoidLogic TriggerNode: outputs its input power while the player is inside the authored trigger volume.</summary>
	internal sealed class TriggerLogicNode : LogicNode
	{
		public Vector3 Center;
		public Rotation Rotation = Rotation.Identity;
		public Vector3 HalfExtents;

		public override void Evaluate( MapLogicRunner runner )
		{
			Value = runner.PlayerInside( Center, Rotation, HalfExtents ) ? Input( runner, this, 0 ) : 0f;
		}
	}

	public static void Build( SerializedFile[] levels, IReadOnlyDictionary<ObjectRef, GameObject> bodies )
	{
		MapLogicRunner runner = null;
		try
		{
			runner = BuildCore( levels, bodies, runner );
			runner.LastError = "";
		}
		catch ( Exception e )
		{
			if ( runner is not null ) runner.LastError = e.ToString();
			Log.Warning( $"[BONELAB] Map logic skipped: {e}" );
		}
	}

	static MapLogicRunner BuildCore( SerializedFile[] levels, IReadOnlyDictionary<ObjectRef, GameObject> bodies, MapLogicRunner runner )
	{
		var runnerGo = new GameObject( true, "MapLogic" );
		runner = runnerGo.AddComponent<MapLogicRunner>();
		var nodes = new Dictionary<ObjectRef, LogicNode>();
		var buttons = new Dictionary<ObjectRef, MapButton>();
		var carts = new Dictionary<ObjectRef, MapCart>();
		var doors = new Dictionary<ObjectRef, MapDoor>();
		var sliders = new List<MapLinearJoint>();
		var doorPairs = new Dictionary<ObjectRef, ObjectRef>();
		var cartMultiStops = new List<MapCartMultiStop>();
		var cartMultiIndexByComponent = new Dictionary<ObjectRef, int>();
		var cartAliases = new Dictionary<ObjectRef, ObjectRef>();

		foreach ( var level in levels )
		{
			foreach ( var comp in level.All( ClassId.MonoBehaviour ) )
			{
				try
				{
					var script = ScriptData.Read( comp );
					var name = script.Name;
					if ( string.IsNullOrEmpty( name ) ) continue;
					int dot = name.LastIndexOf( '.' );
					if ( dot >= 0 ) name = name[(dot + 1)..];

					if ( name == "PowerSource" )
					{
						var node = new PowerNode { Ref = comp };
						var r = script.Fields;
						r.Skip( 12 ); // Subgraph
						r.Bool();
						r.Align();
						node.Constant = r.Single();
						nodes[comp] = node;
					}
					else if ( name == "ButtonNode" )
					{
						var r = script.Fields;
						var links = ReadBaseNode( r );
						float low = r.Single();
						float high = r.Single();
						var jointRef = r.Reference();
						var endTransformRef = r.Reference();
						var button = AttachButton( comp, jointRef, endTransformRef, low, high, bodies, buttons );
						nodes[comp] = new ButtonLogicNode
						{
							Ref = comp,
							Connections = links,
							ButtonIndex = button?.LogicIndex ?? -1
						};
					}
					else if ( name == "ToggleNode" )
					{
						var r = script.Fields;
						var links = ReadBaseNode( r );
						var setDetector = ReadEdgeDetector( r );
						var resetDetector = ReadEdgeDetector( r );
						nodes[comp] = new ToggleLogicNode
						{
							Ref = comp,
							Connections = links,
							SetDetector = setDetector,
							ResetDetector = resetDetector
						};
					}
					else if ( name == "EventAdapter" )
					{
						var r = script.Fields;
						r.Skip( 12 ); // Subgraph
						r.Bool();
						r.Align();
						r.Reference(); // dead _previousNode
						var previous = ReadConnection( r );
						float low = r.Single();
						float high = r.Single();
						var adapter = new EventAdapterNode
						{
							Ref = comp,
							Connections = previous.Ref.IsNull ? [] : [previous],
							LowThreshold = low,
							HighThreshold = high,
							Updated = ReadCalls( r ),
							Rose = ReadCalls( r ),
							Held = ReadCalls( r ),
							Fell = ReadCalls( r ),
							RoseOneShot = ReadCalls( r )
						};
						nodes[comp] = adapter;
					}
					else if ( name == "Cart" )
					{
						var cart = ReadCart( comp, script.Fields, bodies );
						if ( cart is not null )
						{
							cart.LogicIndex = carts.Count;
							carts[comp] = cart;
						}
					}
					else if ( name == "DoorControl" )
					{
						var door = ReadDoorControl( comp, script.Fields, bodies, out var pairedRef );
						if ( door is not null )
						{
							door.LogicIndex = doors.Count;
							doors[comp] = door;
							if ( !pairedRef.IsNull ) doorPairs[comp] = pairedRef;
						}
					}
					else if ( name == "LinearJoint" )
					{
						var r = script.Fields;
						r.Skip( 12 ); // Subgraph
						r.Bool();
						r.Align();
						r.Reference(); // dead _previousNode
						var previous = ReadConnection( r );
						r.Bool(); // _warpOnStart
						r.Align();
						var jointRef = r.Reference();
						bool varyPosition = r.Bool();
						r.Align();
						var minPosition = r.Vector3();
						var maxPosition = r.Vector3();
						bool varyVelocity = r.Bool();
						r.Align();
						var minVelocity = r.Vector3();
						var maxVelocity = r.Vector3();
						var slider = AttachLinearJoint( jointRef, varyPosition, minPosition.x, maxPosition.x, varyVelocity, minVelocity, maxVelocity, bodies, sliders );
						nodes[comp] = new LinearJointNode
						{
							Ref = comp,
							Connections = previous.Ref.IsNull ? [] : [previous],
							SliderIndex = slider?.LogicIndex ?? -1
						};
					}
					else if ( name == "XorNode" )
					{
						var links = ReadBaseNode( script.Fields );
						nodes[comp] = new XorLogicNode { Ref = comp, Connections = links };
					}
					else if ( name == "TriggerNode" )
					{
						var r = script.Fields;
						r.Skip( 12 ); // Subgraph
						r.Bool(); // deprecated
						r.Align();
						r.SkipArray( 12 ); // dead _previous
						var links = ReadConnections( r );
						r.Int32(); // trigger behavior
						r.UInt32(); // layer filter bits
						r.Bool(); // player only
						r.Align();
						r.Bool(); // player or npc only
						r.Align();
						var triggerObjectRef = r.Reference();
						var goRef = triggerObjectRef.IsNull ? comp.Open().Reference() : triggerObjectRef;
						if ( !TryReadTriggerBox( goRef, out var center, out var rotation, out var halfExtents ) )
						{
							Log.Warning( $"[BONELAB] TriggerNode without box collider on {level.Name}" );
							continue;
						}
						nodes[comp] = new TriggerLogicNode
						{
							Ref = comp,
							Connections = links,
							Center = center,
							Rotation = rotation,
							HalfExtents = halfExtents
						};
					}
					else if ( name == "FunicularController" )
					{
						var cartRef = script.Fields.Reference();
						if ( !cartRef.IsNull ) cartAliases[comp] = cartRef;
					}
					else if ( name == "CartMultiStop" )
					{
						var r = script.Fields;
						float maxSpeed = r.Single();
						r.Reference(); // startClip
						r.Reference(); // stopClip
						int floorCount = r.Count( 12 );
						var floorRefs = new ObjectRef[floorCount];
						for ( int i = 0; i < floorCount; i++ ) floorRefs[i] = r.Reference();
						var jointRef = r.Reference();
						r.Reference(); // rb
						var compGo = comp.Open().Reference();
						var bodyGo = FindBodyGameObject( compGo, bodies );
						if ( bodyGo is null ) continue;
						var joint = bodyGo.GetComponentInChildren<SliderJoint>( true );
						if ( joint is null ) continue;
						var startPos = bodyGo.WorldPosition;
						var axis = joint.WorldRotation.Forward.Normal;
						float s0 = joint.TargetPosition;
						var targets = new List<float>( floorCount );
						for ( int i = 0; i < floorCount; i++ )
						{
							var floorPos = WorldPosition( floorRefs[i] );
							targets.Add( s0 - Vector3.Dot( floorPos - startPos, axis ) );
						}
						var lift = bodyGo.Components.Get<MapCartMultiStop>( true ) ?? bodyGo.AddComponent<MapCartMultiStop>();
						lift.LogicIndex = cartMultiStops.Count;
						lift.MaxSpeedUnits = maxSpeed;
						lift.FloorTargets = string.Join( ",", targets.Select( t => t.ToString( CultureInfo.InvariantCulture ) ) );
						cartMultiIndexByComponent[comp] = lift.LogicIndex;
						cartMultiStops.Add( lift );
						bodyGo.Tags.Add( "bonelab_door" );
						Log.Info( $"[BONELAB] CartMultiStop {bodyGo.Name} pos={startPos:F0} floors=[{lift.FloorTargets}] axis={axis:F2} s0={s0:F1}" );
					}
				}
				catch ( Exception e ) when ( e is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException )
				{
					// A script layout we don't know yet; the rest of the map still works.
					Log.Warning( $"[BONELAB] Could not read map logic on {level.Name}: {e.Message}" );
				}
			}
		}

		// Free-sliding elevator doors (slideDoor_A/B) can be pried open with E; their physics also lets a tool pull them.
		var bodyObjects = bodies.Values.Where( go => go is not null && go.IsValid() ).Distinct().ToList();
		var slideDoorGos = bodyObjects.Where( go => go.Name.StartsWith( "slideDoor_", StringComparison.OrdinalIgnoreCase )
			&& go.GetComponentInChildren<SliderJoint>( true ) is not null ).ToList();
		foreach ( var go in slideDoorGos )
		{
			var joint = go.GetComponentInChildren<SliderJoint>( true );
			var pos = go.WorldPosition;
			var partner = slideDoorGos.Where( o => o != go ).OrderBy( o => (o.WorldPosition - pos).LengthSquared ).FirstOrDefault();
			var axis = joint.WorldRotation.Forward.Normal;
			float dot = partner is not null ? Vector3.Dot( pos - partner.WorldPosition, axis ) : 1f;
			var pry = go.Components.Get<MapPryDoor>( true ) ?? go.AddComponent<MapPryDoor>();
			pry.AxisSign = dot >= 0 ? 1f : -1f;
			var anchorPos = joint.Body is not null && joint.Body.IsValid() ? joint.Body.WorldPosition : joint.WorldPosition;
			pry.RestTarget = -Vector3.Dot( joint.WorldPosition - anchorPos, axis );
			pry.LogicIndex = slideDoorGos.IndexOf( go );
			go.Tags.Add( "bonelab_door" );
			Log.Info( $"[BONELAB] PryDoor {go.Name} pos={pos:F0} axis={axis:F2} sign={pry.AxisSign} rest={pry.RestTarget:F2} limits={joint.MinLength:F1}..{joint.MaxLength:F1} anchorParent={joint.Body?.Parent?.Name}" );
		}

		// Giant unpowered blast-door pairs (Quarantine gate) open once when their nearby Skip button is pressed.
		var bigDoors = bodyObjects.Where( go => (go.Name == "BigDoorLeft" || go.Name == "BigDoorRight")
			&& go.Components.Get<MapLinearJoint>() is null && go.GetComponentInChildren<SliderJoint>( true ) is not null ).ToList();
		var usedBigDoors = new HashSet<GameObject>();
		int blastGroup = 0;
		foreach ( var a in bigDoors )
		{
			if ( usedBigDoors.Contains( a ) ) continue;
			var b = bigDoors.Where( o => o != a && !usedBigDoors.Contains( o ) )
				.OrderBy( o => (o.WorldPosition - a.WorldPosition).LengthSquared ).FirstOrDefault();
			if ( b is null || (b.WorldPosition - a.WorldPosition).Length > 500f ) continue;
			usedBigDoors.Add( a );
			usedBigDoors.Add( b );
			var center = (a.WorldPosition + b.WorldPosition) * 0.5f;
			foreach ( var leafGo in new[] { a, b } )
			{
				var joint = leafGo.GetComponentInChildren<SliderJoint>( true );
				var axis = joint.WorldRotation.Forward.Normal;
				float dot = Vector3.Dot( leafGo.WorldPosition - center, axis );
				float sign = dot >= 0 ? 1f : -1f;
				float max = MathF.Max( MathF.Abs( joint.MinLength ), MathF.Abs( joint.MaxLength ) );
				var leaf = leafGo.Components.Get<MapBlastDoorLeaf>( true ) ?? leafGo.AddComponent<MapBlastDoorLeaf>();
				leaf.GroupId = blastGroup;
				float closed = joint.TargetPosition;
				leaf.ClosedTarget = closed;
				leaf.OpenTarget = 0f;
				leafGo.Tags.Add( "bonelab_door" );
				Log.Info( $"[BONELAB] BlastDoor leaf {leafGo.Name} closed={closed:F1} open={leaf.OpenTarget:F1} sign={sign} axis={axis:F2}" );
			}
			var doorGo = new GameObject( true, $"BlastDoor_{blastGroup}" ) { WorldPosition = center };
			var blast = doorGo.AddComponent<MapBlastDoor>();
			blast.GroupId = blastGroup;
			blast.Center = center;
			blast.ButtonRadius = 260f;
			Log.Info( $"[BONELAB] BlastDoor {blastGroup} center={center:F0} leaves={a.Name},{b.Name}" );
			blastGroup++;
		}

		var nodeList = nodes.Values.ToList();
		var nodeIds = new Dictionary<ObjectRef, int>( nodeList.Count );
		for ( int i = 0; i < nodeList.Count; i++ )
		{
			nodeList[i].Id = i;
			nodeIds[nodeList[i].Ref] = i;
		}

		foreach ( var node in nodeList )
		{
			foreach ( var link in node.Connections )
			{
				link.Node = link.Ref.IsNull ? -1 : nodeIds.GetValueOrDefault( link.Ref, -1 );
			}
		}

		var cartIndexByComponent = new Dictionary<ObjectRef, int>( carts.Count );
		foreach ( var (comp, cart) in carts )
			cartIndexByComponent[comp] = cart.LogicIndex;
		foreach ( var (alias, cartRef) in cartAliases )
			if ( carts.TryGetValue( cartRef, out var aliasedCart ) )
				cartIndexByComponent[alias] = aliasedCart.LogicIndex;
		var doorIndexByComponent = new Dictionary<ObjectRef, int>( doors.Count );
		foreach ( var (comp, door) in doors )
			doorIndexByComponent[comp] = door.LogicIndex;
		foreach ( var (comp, pairedRef) in doorPairs )
		{
			if ( doors.TryGetValue( comp, out var door ) && doors.TryGetValue( pairedRef, out var paired ) )
				door.PairedIndex = paired.LogicIndex;
		}

		runner.GraphData = EncodeGraph( nodeList, cartIndexByComponent, doorIndexByComponent, cartMultiIndexByComponent );
		runner.SerializedButtonCount = buttons.Count;
		runner.SerializedCartCount = carts.Count;
		runner.SerializedDoorCount = doors.Count;
		runner.SerializedSliderCount = sliders.Count;
		runner.SerializedCartMultiCount = cartMultiStops.Count;
		return runner;
	}

	static MapButton AttachButton( ObjectRef comp, ObjectRef jointRef, ObjectRef endTransformRef, float low, float high,
		IReadOnlyDictionary<ObjectRef, GameObject> bodies, Dictionary<ObjectRef, MapButton> buttons )
	{
		if ( jointRef.IsNull ) return null;
		var bodyGoRef = jointRef.Open().Reference();
		var bodyGo = FindBodyGameObject( bodyGoRef, bodies );
		if ( bodyGo is null ) return null;
		if ( buttons.TryGetValue( bodyGoRef, out var existing ) ) return existing;

		var rigidbody = bodyGo.Components.Get<Rigidbody>( true ) ?? bodyGo.Components.GetInParent<Rigidbody>( true );
		var joint = bodyGo.GetComponentInChildren<SliderJoint>( true );
		if ( joint is null || rigidbody is null ) return null;

		var button = bodyGo.AddComponent<MapButton>();
		var rest = bodyGo.WorldPosition;
		var axis = joint.WorldRotation.Forward.Normal;
		var endPos = endTransformRef.IsNull ? rest + axis : WorldPosition( endTransformRef );
		float sign = MathF.Sign( Vector3.Dot( endPos - rest, axis ) );
		if ( sign == 0 ) sign = 1;
		var pressDirection = axis * sign;
		float maxTravel = MathF.Abs( joint.MaxLength );
		if ( maxTravel <= 0.0001f && joint.MinLength != 0 ) maxTravel = MathF.Abs( joint.MinLength );
		if ( maxTravel <= 0.0001f ) maxTravel = 0.885f;
		float pressTarget = -Vector3.Dot( pressDirection, axis ) * maxTravel;

		bodyGo.Tags.Add( "bonelab_button" );
		button.Initialize( joint, rigidbody, rest, pressDirection, maxTravel, pressTarget, low, high );
		button.LogicIndex = buttons.Count;
		buttons[bodyGoRef] = button;
		return button;
	}

	static GameObject FindBodyGameObject( ObjectRef gameObjectRef, IReadOnlyDictionary<ObjectRef, GameObject> bodies )
	{
		if ( gameObjectRef.IsNull ) return null;
		var node = SceneNode.Read( gameObjectRef );
		for ( var current = node; current is not null; current = current.Parent )
			if ( bodies.TryGetValue( current.Object, out var go ) && go.IsValid() )
				return go;
		return null;
	}

	static MapCart ReadCart( ObjectRef comp, ObjectReader r, IReadOnlyDictionary<ObjectRef, GameObject> bodies )
	{
		var componentGo = comp.Open().Reference();
		float maxSpeed = r.Single();
		float acceleration = r.Single();
		float launchReturnSeconds = r.Single();
		r.Skip( 36 ); // launchClip, startClip, stopClip
		bool isLauncher = r.Bool();
		r.Align();
		float launchDelay = r.Single();
		r.SkipArray( 12 ); // renderers
		r.Int32(); // materialIndex
		r.Skip( 24 ); // offMat, onMat
		var endTransformRef = r.Reference();
		var jointRef = r.Reference();
		r.Reference(); // rb
		r.Reference(); // kinematicRB

		if ( jointRef.IsNull || endTransformRef.IsNull ) return null;
		var bodyGoRef = jointRef.Open().Reference();
		var bodyGo = FindBodyGameObject( bodyGoRef, bodies ) ?? FindBodyGameObject( componentGo, bodies );
		if ( bodyGo is null ) return null;
		var rigidbody = bodyGo.Components.Get<Rigidbody>( true ) ?? bodyGo.Components.GetInParent<Rigidbody>( true );
		var joint = bodyGo.GetComponentInChildren<SliderJoint>( true );
		if ( rigidbody is null || joint is null ) return null;

		var cart = bodyGo.Components.Get<MapCart>( true ) ?? bodyGo.AddComponent<MapCart>();
		var axis = joint.WorldRotation.Forward.Normal;
		var startPos = rigidbody.WorldPosition;
		var endPos = WorldPosition( endTransformRef );
		float distance = Vector3.Dot( endPos - startPos, axis );
		float s0 = joint.TargetPosition;
		cart.Initialize( joint, rigidbody, s0, distance, maxSpeed, acceleration, isLauncher, launchReturnSeconds );
		return cart;
	}

	static MapLinearJoint AttachLinearJoint( ObjectRef jointRef, bool varyPosition, float minTarget, float maxTarget,
		bool varyVelocity, Vector3 minVelocity, Vector3 maxVelocity,
		IReadOnlyDictionary<ObjectRef, GameObject> bodies, List<MapLinearJoint> sliders )
	{
		if ( jointRef.IsNull ) return null;
		var bodyGoRef = jointRef.Open().Reference();
		var bodyGo = FindBodyGameObject( bodyGoRef, bodies );
		if ( bodyGo is null ) return null;
		var joint = bodyGo.GetComponentInChildren<SliderJoint>( true );
		if ( joint is null ) return null;
		var existing = bodyGo.Components.Get<MapLinearJoint>( true );
		if ( existing is not null ) return existing;
		bodyGo.Tags.Add( "bonelab_door" );
		var slider = bodyGo.AddComponent<MapLinearJoint>();
		slider.Initialize( joint, varyPosition, minTarget, maxTarget, varyVelocity, minVelocity, maxVelocity );
		slider.LogicIndex = sliders.Count;
		sliders.Add( slider );
		return slider;
	}

	static MapDoor ReadDoorControl( ObjectRef comp, ObjectReader r, IReadOnlyDictionary<ObjectRef, GameObject> bodies, out ObjectRef pairedRef )
	{
		pairedRef = default;
		bool freeDoor = r.Bool();
		r.Align();
		pairedRef = r.Reference();
		var axisLink = r.Vector3();
		r.Vector3(); // secondary axis
		r.Bool(); // navBlockEnemies
		r.Align();
		float lockMin = -0.25f, lockMax = 0.25f;
		int lockCount = r.Count( 4 );
		for ( int i = 0; i < lockCount; i++ )
		{
			float value = r.Single();
			if ( i == 0 ) lockMin = value;
			else if ( i == 1 ) lockMax = value;
		}
		bool locked = r.Bool();
		r.Align();
		bool lockClosed = r.Bool();
		r.Align();
		bool hasKey = r.Bool();
		r.Align();
		r.Skip( 60 ); // lock renderer and four materials
		var rbParentRef = r.Reference();
		r.Reference(); // override_Anchor
		r.Reference(); // hinge_Forward
		r.Reference(); // hinge_Backward
		r.Bool(); // UsingThresholds
		r.Align();
		r.Int32(); // SpringLoc
		r.SkipArray( 4 ); // SpringAngles
		r.SkipArray( 4 ); // thr_SpringAngle_UP
		r.SkipArray( 4 ); // thr_SpringAngle_DOWN
		float springStrength = r.Single();
		float springDamper = r.Single();
		float springMaxForce = r.Single();
		bool limitsOn = r.Bool();
		r.Align();
		float limitMax = r.Single();
		float limitMin = r.Single();
		r.Bool(); // FlipLatch
		r.Align();
		var knobRef = r.Reference();
		r.Single(); // KnobThreshOffset
		r.SkipArray( 4 ); // knob_UnlockAngles
		r.Single(); // knob_LimitMax
		r.Single(); // knob_LimitMin
		bool springOpen = r.Bool();
		r.Align();
		r.Int32(); // tar_springLoc
		r.SkipArray( 12 ); // grips
		r.Reference(); // audioPosition_Hinge
		r.Reference(); // audioPosition_Lock
		for ( int i = 0; i < 6; i++ ) r.SkipArray( 12 ); // clip arrays
		r.Single(); // lockAudioThresh
		r.Single(); // anchorAudioThresh
		r.Single(); // anchorAudioVolume
		r.Reference(); // occlusionPortal
		r.Reference(); // navMeshObstacle

		var compGo = comp.Open().Reference();
		var bodyGo = FindBodyGameObject( compGo, bodies );
		if ( bodyGo is null ) return null;
		var body = bodyGo.Components.Get<Rigidbody>( true ) ?? bodyGo.Components.GetInParent<Rigidbody>( true );
		if ( body is null ) return null;

		Vector3 pivotLocal = default;
		var node = SceneNode.Read( compGo );
		foreach ( var c in node.Components )
		{
			if ( c.Class != ClassId.ConfigurableJoint ) continue;
			pivotLocal = Space.Position( JointData.Read( c ).Anchor );
			break;
		}

		var axisWorld = bodyGo.WorldRotation * Space.Direction( axisLink );
		if ( axisWorld.LengthSquared < 1e-6f ) axisWorld = bodyGo.WorldRotation.Up;
		axisWorld = axisWorld.Normal;
		var pivot = bodyGo.WorldPosition + bodyGo.WorldRotation * pivotLocal;
		var hingeRotation = Rotation.FromToRotation( Vector3.Up, axisWorld );
		var hingeGo = new GameObject( true, "Hinge" )
		{
			Parent = bodyGo,
			WorldTransform = new Transform( pivot, hingeRotation )
		};
		var hinge = hingeGo.AddComponent<HingeJoint>();
		if ( !rbParentRef.IsNull )
		{
			var parentGo = FindBodyGameObject( rbParentRef.Open().Reference(), bodies );
			if ( parentGo is not null )
			{
				hinge.Body = new GameObject( true, "Joint" )
				{
					Parent = parentGo,
					WorldTransform = new Transform( pivot, hingeRotation )
				};
			}
		}
		hinge.EnableCollision = false;
		hinge.MinAngle = limitMin;
		hinge.MaxAngle = limitMax;
		hinge.LimitEnabled = limitsOn;
		hinge.Motor = HingeJoint.MotorMode.TargetAngle;
		hinge.TargetAngle = 0;
		hinge.Frequency = springStrength >= 1e7f ? 0.65f : springStrength >= 1e6f ? 0.55f : 0.5f;
		hinge.DampingRatio = Math.Clamp( 0.75f + springDamper / MathF.Max( springStrength, 1f ), 0.85f, 1.2f );

		bodyGo.Tags.Add( "bonelab_door" );
		if ( !knobRef.IsNull && bodies.TryGetValue( knobRef, out var knobGo ) && knobGo is not null )
			knobGo.Tags.Add( "bonelab_door" );
		var door = bodyGo.Components.Get<MapDoor>( true ) ?? bodyGo.AddComponent<MapDoor>();
		door.Initialize( hinge, body, limitsOn, limitMin, limitMax, lockMin, lockMax, locked && !freeDoor, hasKey, freeDoor, pivot, axisWorld );
		return door;
	}

	static Vector3 WorldPosition( ObjectRef transformRef )
	{
		var go = transformRef.Open().Reference();
		if ( go.IsNull ) return default;
		var node = SceneNode.Read( go );
		return node.World.Transform( default );
	}

	static bool TryReadTriggerBox( ObjectRef goRef, out Vector3 center, out Rotation rotation, out Vector3 halfExtents )
	{
		center = default;
		rotation = Rotation.Identity;
		halfExtents = default;
		if ( goRef.IsNull ) return false;
		var node = SceneNode.Read( goRef );
		if ( !node.World.TryDecompose( out var box ) ) return false;
		foreach ( var component in node.Components )
		{
			if ( !ColliderData.Is( component.Class ) ) continue;
			var shape = new ColliderData( component );
			if ( shape.Type == ClassId.BoxCollider )
			{
				center = node.World.Transform( Space.Position( shape.Center ) );
				rotation = box.Rotation;
				halfExtents = Space.Size( shape.Size ) * box.Scale.Abs() * (Space.Scale * 0.5f);
				return true;
			}
			if ( shape.Type == ClassId.SphereCollider )
			{
				var scale = box.Scale.Abs();
				float largest = MathF.Max( scale.x, MathF.Max( scale.y, scale.z ) );
				float radius = shape.Radius * largest * Space.Scale;
				center = node.World.Transform( Space.Position( shape.Center ) );
				rotation = box.Rotation;
				halfExtents = new Vector3( radius, radius, radius );
				return true;
			}
		}
		return false;
	}

	static List<ParsedConnection> ReadBaseNode( ObjectReader r )
	{
		r.Skip( 12 ); // Subgraph
		r.Bool(); // deprecated
		r.Align();
		r.SkipArray( 12 ); // dead _previous array
		return ReadConnections( r );
	}

	static List<ParsedConnection> ReadConnections( ObjectReader r )
	{
		int count = r.Count( 24 );
		var list = new List<ParsedConnection>( count );
		for ( int i = 0; i < count; i++ )
			list.Add( ReadConnection( r ) );
		return list;
	}

	static ParsedConnection ReadConnection( ObjectReader r )
	{
		var node = r.Reference();
		r.UInt32(); // output port
		bool inline = r.Bool();
		r.Align();
		float power = r.Single();
		return new() { Ref = node, Inline = inline, Power = power };
	}

	static EdgeDetectorData ReadEdgeDetector( ObjectReader r ) => new()
	{
		HighThreshold = r.Single(),
		LowThreshold = r.Single(),
		Behavior = r.Int32(),
		MaxRepeatRate = r.Single()
	};

	static List<EventCall> ReadCalls( ObjectReader r )
	{
		int count = r.Count( 16 );
		if ( count == 0 ) return [];
		var calls = new List<EventCall>( count );
		for ( int i = 0; i < count; i++ )
		{
			var target = r.Reference();
			var method = r.String();
			int argCount = r.Count( 40 );
			int arg = 0;
			for ( int a = 0; a < argCount; a++ )
			{
				r.Int32(); // type
				int value = r.Int32();
				if ( a == 0 ) arg = value;
				r.String(); // string
				r.Single(); r.Single(); r.Single(); r.Single();
				r.Reference(); // object
			}
			calls.Add( new() { Target = target, Method = method, Arg = arg } );
		}
		return calls;
	}

	static string Bits( float value ) => BitConverter.SingleToInt32Bits( value ).ToString( CultureInfo.InvariantCulture );

	static float Unbits( string text ) => BitConverter.Int32BitsToSingle( int.Parse( text, CultureInfo.InvariantCulture ) );

	static string EncodeLinks( List<ParsedConnection> links )
	{
		if ( links.Count == 0 ) return "";
		var sb = new StringBuilder();
		for ( int i = 0; i < links.Count; i++ )
		{
			if ( i > 0 ) sb.Append( ',' );
			var link = links[i];
			sb.Append( link.Node ).Append( ':' ).Append( link.Inline ? '1' : '0' ).Append( ':' ).Append( Bits( link.Power ) );
		}
		return sb.ToString();
	}

	static List<ParsedConnection> DecodeLinks( string text )
	{
		var list = new List<ParsedConnection>();
		if ( string.IsNullOrEmpty( text ) ) return list;
		foreach ( var item in text.Split( ',' ) )
		{
			var parts = item.Split( ':' );
			if ( parts.Length < 3 ) continue;
			list.Add( new()
			{
				Node = int.Parse( parts[0], CultureInfo.InvariantCulture ),
				Inline = parts[1] == "1",
				Power = Unbits( parts[2] )
			} );
		}
		return list;
	}

	static string EncodeEdge( EdgeDetectorData edge ) =>
		$"{Bits( edge.HighThreshold )},{Bits( edge.LowThreshold )},{edge.Behavior.ToString( CultureInfo.InvariantCulture )},{Bits( edge.MaxRepeatRate )}";

	static EdgeDetectorData DecodeEdge( string text )
	{
		var parts = text.Split( ',' );
		return new()
		{
			HighThreshold = Unbits( parts[0] ),
			LowThreshold = Unbits( parts[1] ),
			Behavior = int.Parse( parts[2], CultureInfo.InvariantCulture ),
			MaxRepeatRate = Unbits( parts[3] )
		};
	}

	static string EncodeCalls( List<EventCall> calls, Dictionary<ObjectRef, int> cartIndices, Dictionary<ObjectRef, int> doorIndices, Dictionary<ObjectRef, int> cartMultiIndices )
	{
		var sb = new StringBuilder();
		bool first = true;
		foreach ( var call in calls )
		{
			if ( call.Target.IsNull ) continue;
			if ( string.IsNullOrEmpty( call.Method ) || call.Method.AsSpan().IndexOfAny( ",:\t\n" ) >= 0 ) continue;
			char kind;
			int index;
			if ( cartIndices.TryGetValue( call.Target, out index ) && index >= 0 )
				kind = 'c';
			else if ( doorIndices.TryGetValue( call.Target, out index ) && index >= 0 )
				kind = 'd';
			else if ( cartMultiIndices.TryGetValue( call.Target, out index ) && index >= 0 )
				kind = 'm';
			else
				continue;
			if ( !first ) sb.Append( ',' );
			first = false;
			sb.Append( kind ).Append( index.ToString( CultureInfo.InvariantCulture ) ).Append( ':' ).Append( call.Method )
				.Append( ':' ).Append( call.Arg.ToString( CultureInfo.InvariantCulture ) );
		}
		return sb.ToString();
	}

	static List<EventCall> DecodeCalls( string text )
	{
		var list = new List<EventCall>();
		if ( string.IsNullOrEmpty( text ) ) return list;
		foreach ( var item in text.Split( ',' ) )
		{
			int split = item.IndexOf( ':' );
			if ( split <= 1 ) continue;
			char kind = item[0];
			if ( kind != 'c' && kind != 'd' && kind != 'm' ) continue;
			int index = int.Parse( item.AsSpan( 1, split - 1 ), CultureInfo.InvariantCulture );
			var rest = item[(split + 1)..];
			string method = rest;
			int arg = 0;
			int argSplit = rest.LastIndexOf( ':' );
			if ( argSplit > 0 )
			{
				var argText = rest[(argSplit + 1)..];
				if ( int.TryParse( argText, CultureInfo.InvariantCulture, out var parsed ) )
				{
					method = rest[..argSplit];
					arg = parsed;
				}
			}
			list.Add( new()
			{
				CartIndex = kind == 'c' ? index : -1,
				DoorIndex = kind == 'd' ? index : -1,
				CartMultiIndex = kind == 'm' ? index : -1,
				Method = method,
				Arg = arg
			} );
		}
		return list;
	}

	static string EncodeGraph( List<LogicNode> nodes, Dictionary<ObjectRef, int> cartIndices, Dictionary<ObjectRef, int> doorIndices, Dictionary<ObjectRef, int> cartMultiIndices )
	{
		var sb = new StringBuilder();
		for ( int i = 0; i < nodes.Count; i++ )
		{
			if ( i > 0 ) sb.Append( '\n' );
			var node = nodes[i];
			switch ( node )
			{
				case PowerNode power:
					sb.Append( "P\t" ).Append( Bits( power.Constant ) );
					break;
				case ButtonLogicNode button:
					sb.Append( "B\t" ).Append( EncodeLinks( button.Connections ) ).Append( '\t' ).Append( button.ButtonIndex.ToString( CultureInfo.InvariantCulture ) );
					break;
				case ToggleLogicNode toggle:
					sb.Append( "T\t" ).Append( EncodeLinks( toggle.Connections ) )
						.Append( '\t' ).Append( EncodeEdge( toggle.SetDetector ) )
						.Append( '\t' ).Append( EncodeEdge( toggle.ResetDetector ) );
					break;
				case XorLogicNode xor:
					sb.Append( "X\t" ).Append( EncodeLinks( xor.Connections ) );
					break;
				case LinearJointNode linear:
					sb.Append( "L\t" ).Append( EncodeLinks( linear.Connections ) )
						.Append( '\t' ).Append( linear.SliderIndex.ToString( CultureInfo.InvariantCulture ) );
					break;
				case TriggerLogicNode trigger:
					sb.Append( "G\t" ).Append( EncodeLinks( trigger.Connections ) )
						.Append( '\t' ).Append( Bits( trigger.Center.x ) ).Append( ':' ).Append( Bits( trigger.Center.y ) ).Append( ':' ).Append( Bits( trigger.Center.z ) )
						.Append( '\t' ).Append( Bits( trigger.Rotation.x ) ).Append( ':' ).Append( Bits( trigger.Rotation.y ) ).Append( ':' ).Append( Bits( trigger.Rotation.z ) ).Append( ':' ).Append( Bits( trigger.Rotation.w ) )
						.Append( '\t' ).Append( Bits( trigger.HalfExtents.x ) ).Append( ':' ).Append( Bits( trigger.HalfExtents.y ) ).Append( ':' ).Append( Bits( trigger.HalfExtents.z ) );
					break;
				case EventAdapterNode adapter:
					sb.Append( "E\t" ).Append( EncodeLinks( adapter.Connections ) )
						.Append( '\t' ).Append( Bits( adapter.LowThreshold ) )
						.Append( '\t' ).Append( Bits( adapter.HighThreshold ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.Updated, cartIndices, doorIndices, cartMultiIndices ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.Rose, cartIndices, doorIndices, cartMultiIndices ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.Held, cartIndices, doorIndices, cartMultiIndices ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.Fell, cartIndices, doorIndices, cartMultiIndices ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.RoseOneShot, cartIndices, doorIndices, cartMultiIndices ) );
					break;
			}
		}
		return sb.ToString();
	}

	static Vector3 DecodeVector( string text )
	{
		var p = text.Split( ':' );
		return p.Length >= 3 ? new Vector3( Unbits( p[0] ), Unbits( p[1] ), Unbits( p[2] ) ) : default;
	}

	static Rotation DecodeRotation( string text )
	{
		var p = text.Split( ':' );
		return p.Length >= 4 ? new Rotation( Unbits( p[0] ), Unbits( p[1] ), Unbits( p[2] ), Unbits( p[3] ) ) : Rotation.Identity;
	}

	internal static List<LogicNode> DecodeGraph( string graph )
	{
		var nodes = new List<LogicNode>();
		if ( string.IsNullOrEmpty( graph ) ) return nodes;
		foreach ( var line in graph.Split( '\n' ) )
		{
			if ( string.IsNullOrEmpty( line ) ) continue;
			var fields = line.Split( '\t' );
			if ( fields.Length == 0 ) continue;
			LogicNode node = fields[0] switch
			{
				"P" when fields.Length >= 2 => new PowerNode { Constant = Unbits( fields[1] ) },
				"B" when fields.Length >= 3 => new ButtonLogicNode
				{
					Connections = DecodeLinks( fields[1] ),
					ButtonIndex = int.Parse( fields[2], CultureInfo.InvariantCulture )
				},
				"T" when fields.Length >= 4 => new ToggleLogicNode
				{
					Connections = DecodeLinks( fields[1] ),
					SetDetector = DecodeEdge( fields[2] ),
					ResetDetector = DecodeEdge( fields[3] )
				},
				"X" when fields.Length >= 2 => new XorLogicNode
				{
					Connections = DecodeLinks( fields[1] )
				},
				"L" when fields.Length >= 3 => new LinearJointNode
				{
					Connections = DecodeLinks( fields[1] ),
					SliderIndex = int.Parse( fields[2], CultureInfo.InvariantCulture )
				},
				"G" when fields.Length >= 5 => new TriggerLogicNode
				{
					Connections = DecodeLinks( fields[1] ),
					Center = DecodeVector( fields[2] ),
					Rotation = DecodeRotation( fields[3] ),
					HalfExtents = DecodeVector( fields[4] )
				},
				"E" when fields.Length >= 9 => new EventAdapterNode
				{
					Connections = DecodeLinks( fields[1] ),
					LowThreshold = Unbits( fields[2] ),
					HighThreshold = Unbits( fields[3] ),
					Updated = DecodeCalls( fields[4] ),
					Rose = DecodeCalls( fields[5] ),
					Held = DecodeCalls( fields[6] ),
					Fell = DecodeCalls( fields[7] ),
					RoseOneShot = DecodeCalls( fields[8] )
				},
				_ => null
			};
			if ( node is null ) continue;
			node.Id = nodes.Count;
			nodes.Add( node );
		}
		return nodes;
	}
}

public sealed class MapLogicRunner : Component
{
	[Property, Hide] public string GraphData { get; set; } = "";
	[Property, Hide] public int SerializedButtonCount { get; set; }
	[Property, Hide] public int SerializedCartCount { get; set; }
	[Property, Hide] public int SerializedDoorCount { get; set; }
	[Property, Hide] public int SerializedSliderCount { get; set; }
	[Property, Hide] public int SerializedCartMultiCount { get; set; }

	internal List<MapLogic.LogicNode> Nodes = [];
	internal List<MapButton> Buttons = [];
	internal List<MapCart> Carts = [];
	internal List<MapDoor> Doors = [];
	internal List<MapLinearJoint> Sliders = [];
	internal List<MapCartMultiStop> CartMultiStops = [];

	int frame;
	bool bound;

	public string LastError { get; internal set; }
	public int NodeCount => Nodes.Count;
	public int ButtonCount => Buttons.Count;
	public int CartCount => Carts.Count;
	public int DoorCount => Doors.Count;
	public int SliderCount => Sliders.Count;
	public bool IsBound => bound;

	protected override void OnStart()
	{
		Bind();
	}

	void Bind()
	{
		Nodes = MapLogic.DecodeGraph( GraphData );
		Buttons = new List<MapButton>( SerializedButtonCount );
		for ( int i = 0; i < SerializedButtonCount; i++ ) Buttons.Add( null );
		if ( Scene is not null )
		{
			foreach ( var button in Scene.GetAll<MapButton>() )
			{
				int index = button.LogicIndex;
				if ( (uint)index < (uint)Buttons.Count ) Buttons[index] = button;
			}
		}
		Carts = new List<MapCart>( SerializedCartCount );
		for ( int i = 0; i < SerializedCartCount; i++ ) Carts.Add( null );
		if ( Scene is not null )
		{
			foreach ( var cart in Scene.GetAll<MapCart>() )
			{
				int index = cart.LogicIndex;
				if ( (uint)index < (uint)Carts.Count ) Carts[index] = cart;
			}
		}
		Doors = new List<MapDoor>( SerializedDoorCount );
		for ( int i = 0; i < SerializedDoorCount; i++ ) Doors.Add( null );
		if ( Scene is not null )
		{
			foreach ( var door in Scene.GetAll<MapDoor>() )
			{
				int index = door.LogicIndex;
				if ( (uint)index < (uint)Doors.Count ) Doors[index] = door;
				door.Runner = this;
			}
		}
		Sliders = new List<MapLinearJoint>( SerializedSliderCount );
		for ( int i = 0; i < SerializedSliderCount; i++ ) Sliders.Add( null );
		if ( Scene is not null )
		{
			foreach ( var slider in Scene.GetAll<MapLinearJoint>() )
			{
				int index = slider.LogicIndex;
				if ( (uint)index < (uint)Sliders.Count ) Sliders[index] = slider;
				slider.Bind();
			}
		}
		CartMultiStops = new List<MapCartMultiStop>( SerializedCartMultiCount );
		for ( int i = 0; i < SerializedCartMultiCount; i++ ) CartMultiStops.Add( null );
		if ( Scene is not null )
		{
			foreach ( var lift in Scene.GetAll<MapCartMultiStop>() )
			{
				int index = lift.LogicIndex;
				if ( (uint)index < (uint)CartMultiStops.Count ) CartMultiStops[index] = lift;
			}
		}
		ApplyButtonCollisionRules();
		bound = true;
	}

	internal MapButton GetButton( int index ) => index >= 0 && index < Buttons.Count ? Buttons[index] : null;
	internal MapDoor GetDoor( int index ) => index >= 0 && index < Doors.Count ? Doors[index] : null;
	internal MapLinearJoint GetSlider( int index ) => index >= 0 && index < Sliders.Count ? Sliders[index] : null;

	internal bool PlayerInside( Vector3 center, Rotation rotation, Vector3 halfExtents )
	{
		if ( Scene is null ) return false;
		var player = Scene.GetAll<PlayerController>().FirstOrDefault();
		if ( player is null || !player.IsValid() ) return false;
		var pos = player.GameObject.WorldPosition + Vector3.Up * 40f;
		var local = rotation.Inverse * (pos - center);
		return MathF.Abs( local.x ) <= halfExtents.x && MathF.Abs( local.y ) <= halfExtents.y && MathF.Abs( local.z ) <= halfExtents.z;
	}

	/// <summary>Button bodies and door leaves sit inside static housings, so keep them from colliding with static level physics.</summary>
	void ApplyButtonCollisionRules()
	{
		if ( Scene is null ) return;

		foreach ( var button in Buttons )
			if ( button is not null ) button.GameObject.Tags.Add( "bonelab_button" );
		foreach ( var door in Doors )
			if ( door is not null ) door.GameObject.Tags.Add( "bonelab_door" );
		foreach ( var slider in Sliders )
			if ( slider is not null ) slider.GameObject.Tags.Add( "bonelab_door" );
		foreach ( var pry in Scene.GetAll<MapPryDoor>() )
			if ( pry is not null && pry.IsValid() ) pry.GameObject.Tags.Add( "bonelab_door" );
		foreach ( var leaf in Scene.GetAll<MapBlastDoorLeaf>() )
			if ( leaf is not null && leaf.IsValid() ) leaf.GameObject.Tags.Add( "bonelab_door" );
		foreach ( var lift in Scene.GetAll<MapCartMultiStop>() )
			if ( lift is not null && lift.IsValid() ) lift.GameObject.Tags.Add( "bonelab_door" );

		foreach ( var collider in Scene.GetAll<PhysicsCollider>() )
		{
			if ( collider.Static )
				collider.GameObject.Tags.Add( "bonelab_static" );
		}

		var rules = Scene.PhysicsWorld?.CollisionRules;
		if ( rules is null ) return;
		rules.Pairs ??= [];
		rules.Pairs[("bonelab_static", "bonelab_button")] = Sandbox.Physics.CollisionRules.Result.Ignore;
		rules.Pairs[("bonelab_static", "bonelab_door")] = Sandbox.Physics.CollisionRules.Result.Ignore;
		rules.Pairs[("bonelab_door", "bonelab_door")] = Sandbox.Physics.CollisionRules.Result.Ignore;
	}

	protected override void OnUpdate()
	{
		if ( !bound ) Bind();
		if ( !bound ) return;

		float dt = MathF.Min( Time.Delta, 0.05f );
		foreach ( var button in Buttons )
			if ( button is not null ) button.Tick( dt );
		foreach ( var cart in Carts )
			if ( cart is not null ) cart.Tick( dt );
		foreach ( var door in Doors )
			if ( door is not null ) door.Tick( dt );

		frame++;
		foreach ( var node in Nodes ) Evaluate( node );
	}

	void Evaluate( MapLogic.LogicNode node )
	{
		if ( node.Frame == frame ) return;
		node.Frame = frame;
		foreach ( var link in node.Connections )
		{
			if ( (uint)link.Node < (uint)Nodes.Count )
				Evaluate( Nodes[link.Node] );
		}
		node.Evaluate( this );
	}

	internal float Input( MapLogic.ParsedConnection link )
	{
		if ( link.Inline ) return link.Power;
		return (uint)link.Node < (uint)Nodes.Count ? Nodes[link.Node].Value : 0;
	}

	internal void ExecuteCall( MapLogic.EventCall call )
	{
		if ( (uint)call.CartIndex < (uint)Carts.Count )
			Carts[call.CartIndex]?.HandleCall( call.Method );
		else if ( (uint)call.DoorIndex < (uint)Doors.Count )
			Doors[call.DoorIndex]?.HandleCall( call.Method );
		else if ( (uint)call.CartMultiIndex < (uint)CartMultiStops.Count )
			CartMultiStops[call.CartMultiIndex]?.HandleCall( call.Method, call.Arg );
	}
}

/// <summary>A spring-loaded BONELAB button. It can be pushed physically or used with the use key.</summary>
public sealed class MapButton : Component, Component.IPressable
{
	[Property, Hide] public int LogicIndex { get; set; } = -1;
	[Property, Hide] public Vector3 RestPosition { get; set; }
	[Property, Hide] public Vector3 PressDirection { get; set; } = Vector3.Up;
	[Property, Hide] public float MaxTravel { get; set; } = 1f;
	[Property, Hide] public float PressTarget { get; set; }
	[Property, Hide] public float LowThreshold { get; set; } = 0.05f;
	[Property, Hide] public float HighThreshold { get; set; } = 0.95f;

	SliderJoint _joint;
	Rigidbody _body;
	float _appliedTarget;
	bool _usePressed;
	bool _pressed;

	public bool LogicallyPressed => _pressed;

	internal void Initialize( SliderJoint joint, Rigidbody body, Vector3 rest, Vector3 pressDirection, float maxTravel,
		float pressTarget, float low, float high )
	{
		RestPosition = rest;
		PressDirection = pressDirection;
		MaxTravel = MathF.Max( maxTravel, 0.0001f );
		PressTarget = pressTarget;
		if ( low > 0 && low < 1 ) LowThreshold = low;
		if ( high > 0 && high < 1 ) HighThreshold = high;
		if ( HighThreshold <= LowThreshold ) HighThreshold = MathF.Min( LowThreshold + 0.5f, 0.99f );
		Resolve( joint, body );
	}

	void Resolve( SliderJoint joint = null, Rigidbody body = null )
	{
		_joint = joint ?? GetComponentInChildren<SliderJoint>( true );
		_body = body ?? Components.Get<Rigidbody>( true ) ?? Components.GetInParent<Rigidbody>( true );
		_usePressed = false;
		_pressed = false;
		_appliedTarget = 0;

		// The Unity spring is capped at 150 N, which keeps these easy to press. A softer spring does the same here.
		if ( _body is not null ) _body.Gravity = false;
		if ( _joint is not null )
		{
			_joint.Motor = SliderJoint.MotorMode.TargetPosition;
			_joint.Frequency = 8f;
			_joint.DampingRatio = 0.6f;
			_joint.TargetPosition = 0;
		}
	}

	protected override void OnStart()
	{
		Resolve();
	}

	internal void Tick( float dt )
	{
		if ( _joint is null || _body is null || !_body.IsValid() ) return;

		float target = _usePressed ? PressTarget : 0f;
		if ( MathF.Abs( target - _appliedTarget ) > 0.0001f )
		{
			_joint.TargetPosition = target;
			_appliedTarget = target;
		}

		float fraction = PressFraction;
		if ( _usePressed )
		{
			_pressed = true;
		}
		else if ( !_pressed && fraction >= HighThreshold )
		{
			_pressed = true;
		}
		else if ( _pressed && fraction <= LowThreshold )
		{
			_pressed = false;
		}
	}

	public float PressFraction
	{
		get
		{
			if ( MaxTravel <= 0.0001f ) return 0;
			// Buttons mounted on a moving cart follow the joint's connected frame instead of a fixed world position.
			var anchor = _joint?.Body;
			var rest = anchor.IsValid() ? anchor.WorldPosition : RestPosition;
			float displacement = Vector3.Dot( GameObject.WorldPosition - rest, PressDirection ) / MaxTravel;
			return Math.Clamp( displacement, 0, 1 );
		}
	}

	bool Component.IPressable.CanPress( Component.IPressable.Event e ) => true;

	bool Component.IPressable.Press( Component.IPressable.Event e )
	{
		_usePressed = true;
		return true;
	}

	bool Component.IPressable.Pressing( Component.IPressable.Event e ) => true;

	void Component.IPressable.Release( Component.IPressable.Event e ) => _usePressed = false;

	Component.IPressable.Tooltip? Component.IPressable.GetTooltip( Component.IPressable.Event e ) =>
		new( "Button", "touch_app", "Press", true );
}

/// <summary>Drives a BONELAB Cart between its starting transform and its end transform.</summary>
public sealed class MapCart : Component
{
	[Property, Hide] public int LogicIndex { get; set; } = -1;
	[Property, Hide] public float S0 { get; set; }
	[Property, Hide] public float Distance { get; set; }
	[Property, Hide] public float MaxSpeedUnits { get; set; } = 3f;
	[Property, Hide] public float AccelerationUnits { get; set; } = 2f;
	[Property, Hide] public bool IsLauncher { get; set; }
	[Property, Hide] public float LaunchReturnSeconds { get; set; } = 8f;

	SliderJoint _joint;
	float _maxSpeed;
	float _acceleration;
	float _launchTimer;
	int _targetFloor;
	float _target;
	float _speed;
	float _appliedTarget;

	public int TargetFloor => _targetFloor;
	public float CurrentTarget => _target;
	public float CurrentSpeed => _speed;

	internal void Initialize( SliderJoint joint, Rigidbody body, float s0, float distance, float maxSpeed, float acceleration,
		bool isLauncher, float launchReturn )
	{
		S0 = s0;
		Distance = distance;
		MaxSpeedUnits = maxSpeed;
		AccelerationUnits = acceleration;
		IsLauncher = isLauncher;
		LaunchReturnSeconds = launchReturn;
		Resolve( joint );
	}

	void Resolve( SliderJoint joint = null )
	{
		_joint = joint ?? GetComponentInChildren<SliderJoint>( true );
		_maxSpeed = Math.Clamp( MaxSpeedUnits, 0.25f, 50f ) * Space.Scale;
		_acceleration = Math.Clamp( AccelerationUnits, 0.25f, 100f ) * Space.Scale;
		_launchTimer = 0;
		_targetFloor = 0;
		_target = S0;
		_speed = 0;
		_appliedTarget = S0;
		if ( _joint is not null )
		{
			_joint.Motor = SliderJoint.MotorMode.TargetPosition;
			_joint.Frequency = 5f;
			_joint.DampingRatio = 1.4f;
			_joint.TargetPosition = S0;
		}
	}

	protected override void OnStart()
	{
		Resolve();
	}

	public void GoForward() => _targetFloor = 1;
	public void GoBackward() => _targetFloor = 0;
	public void Go() => _targetFloor = _targetFloor == 0 ? 1 : 0;

	public void Launch()
	{
		_targetFloor = 1;
		if ( IsLauncher ) _launchTimer = MathF.Max( LaunchReturnSeconds, 0.1f );
	}

	public void CancelLaunch() => _targetFloor = 0;

	public void HandleCall( string method )
	{
		switch ( method )
		{
			case "GoForward":
			case "CartForwards":
				GoForward(); break;
			case "GoBackward":
			case "CartBackwards":
				GoBackward(); break;
			case "Go":
			case "CartGo":
				Go(); break;
			case "Launch":
			case "DelayedLaunch": Launch(); break;
			case "CancelLaunch": CancelLaunch(); break;
			case "Drop": GoBackward(); break;
		}
	}

	internal void Tick( float dt )
	{
		if ( _joint is null || !_joint.IsValid() ) return;

		if ( IsLauncher && _launchTimer > 0 )
		{
			_launchTimer -= dt;
			if ( _launchTimer <= 0 ) _targetFloor = 0;
		}

		float goal = _targetFloor == 1 ? S0 - Distance : S0;
		goal = Math.Clamp( goal, MathF.Min( _joint.MinLength, _joint.MaxLength ), MathF.Max( _joint.MinLength, _joint.MaxLength ) );
		float difference = goal - _target;
		if ( MathF.Abs( difference ) > 0.01f )
		{
			_speed = MathF.Min( _speed + _acceleration * dt, _maxSpeed );
			float step = _speed * dt;
			if ( MathF.Abs( difference ) <= step )
			{
				_target = goal;
				_speed = 0;
			}
			else
			{
				_target += MathF.Sign( difference ) * step;
			}
		}
		else
		{
			_target = goal;
			_speed = 0;
		}

		if ( MathF.Abs( _target - _appliedTarget ) > 0.001f )
		{
			_joint.TargetPosition = _target;
			_appliedTarget = _target;
		}
	}
}


/// <summary>A swinging BONELAB DoorControl door, rebuilt as a physical hinge with a closing spring and interactable lock.</summary>
public sealed class MapDoor : Component, Component.IPressable
{
	[Property, Hide] public int LogicIndex { get; set; } = -1;
	[Property, Hide] public int PairedIndex { get; set; } = -1;
	[Property, Hide] public bool LimitsOn { get; set; } = true;
	[Property, Hide] public float LimitMin { get; set; } = -120f;
	[Property, Hide] public float LimitMax { get; set; } = 120f;
	[Property, Hide] public float LockMin { get; set; } = -0.25f;
	[Property, Hide] public float LockMax { get; set; } = 0.25f;
	[Property, Hide] public bool InitiallyLocked { get; set; }
	[Property, Hide] public bool HasKey { get; set; }
	[Property, Hide] public bool FreeDoor { get; set; }
	[Property, Hide] public Vector3 Pivot { get; set; }
	[Property, Hide] public Vector3 HingeAxis { get; set; } = Vector3.Up;

	internal MapLogicRunner Runner;

	HingeJoint _hinge;
	Rigidbody _body;
	Vector3 _centerLocal;
	bool _locked;

	public bool Locked => _locked;
	public float Angle => _hinge is not null && _hinge.IsValid() ? _hinge.Angle : 0;

	internal void Initialize( HingeJoint hinge, Rigidbody body, bool limitsOn, float limitMin, float limitMax,
		float lockMin, float lockMax, bool locked, bool hasKey, bool freeDoor, Vector3 pivot, Vector3 hingeAxis )
	{
		LimitsOn = limitsOn;
		LimitMin = limitMin;
		LimitMax = limitMax;
		LockMin = lockMin;
		LockMax = lockMax;
		InitiallyLocked = locked;
		HasKey = hasKey;
		FreeDoor = freeDoor;
		Pivot = pivot;
		HingeAxis = hingeAxis;
		_hinge = hinge;
		_body = body;
		_locked = locked;
		_centerLocal = default;
		ApplyLimits();
	}

	void Resolve()
	{
		_hinge ??= GetComponentInChildren<HingeJoint>( true );
		_body ??= Components.Get<Rigidbody>( true ) ?? Components.GetInParent<Rigidbody>( true );
		_centerLocal = GameObject.GetLocalBounds().Center;
		if ( _centerLocal.LengthSquared < 0.01f ) _centerLocal = new Vector3( 0, 0, 20f );
		_locked = InitiallyLocked && !FreeDoor;
		ApplyLimits();
	}

	protected override void OnStart()
	{
		Resolve();
	}

	internal void Tick( float dt )
	{
		if ( !_locked && _body is not null && _body.IsValid() && MathF.Abs( Angle ) > 0.2f )
			_body.Sleeping = false;
	}

	void ApplyLimits()
	{
		if ( _hinge is null ) return;
		if ( _locked )
		{
			_hinge.MinAngle = LockMin;
			_hinge.MaxAngle = LockMax;
			_hinge.LimitEnabled = true;
		}
		else
		{
			_hinge.MinAngle = LimitMin;
			_hinge.MaxAngle = LimitMax;
			_hinge.LimitEnabled = LimitsOn;
		}
	}

	void SetLockedInternal( bool state )
	{
		_locked = state;
		ApplyLimits();
	}

	internal MapDoor Pair => Runner is null ? null : Runner.GetDoor( PairedIndex );

	void SetLockedPair( bool state )
	{
		SetLockedInternal( state );
		var pair = Pair;
		if ( pair is not null && pair != this ) pair.SetLockedInternal( state );
	}

	public void ToggleLock() => SetLockedPair( !_locked );

	void SwingOpen( Vector3 playerPosition, bool hasSource )
	{
		if ( _body is null || !_body.IsValid() ) return;
		var axis = HingeAxis.Normal;
		var center = GameObject.WorldPosition + GameObject.WorldRotation * _centerLocal;
		var away = hasSource ? center - playerPosition : GameObject.WorldRotation.Forward;
		away -= axis * Vector3.Dot( away, axis );
		if ( away.LengthSquared < 0.0001f ) away = GameObject.WorldRotation.Forward;
		away = away.Normal;
		var lever = center - Pivot;
		lever -= axis * Vector3.Dot( lever, axis );
		if ( lever.LengthSquared < 0.0001f ) lever = GameObject.WorldRotation.Right;
		var tangent = Vector3.Cross( axis, lever ).Normal;
		float sign = Vector3.Dot( tangent, away ) >= 0 ? 1f : -1f;

		_body.Sleeping = false;
		_body.AngularVelocity += axis * (sign * 450f * (MathF.PI / 180f));
	}

	internal void HandleCall( string method )
	{
		switch ( method )
		{
			case "KEYLOCKUNLOCK":
				ToggleLock();
				break;
			case "BREAKLOCK":
			case "DOORBROKEN":
				SetLockedPair( false );
				break;
			case "KNOBLOCK":
				SetLockedPair( true );
				break;
			case "ForceOpenPlayerDoor":
			case "Open":
			case "set_open":
				SetLockedPair( false );
				SwingOpen( default, false );
				break;
		}
	}

	bool Component.IPressable.CanPress( Component.IPressable.Event e ) => true;

	bool Component.IPressable.Press( Component.IPressable.Event e )
	{
		if ( _locked ) SetLockedPair( false );
		bool hasSource = e.Source is not null && e.Source.GameObject.IsValid();
		SwingOpen( hasSource ? e.Source.GameObject.WorldPosition : default, hasSource );
		return true;
	}

	Component.IPressable.Tooltip? Component.IPressable.GetTooltip( Component.IPressable.Event e ) =>
		_locked
			? new( "Unlock door", "lock_open", "Unlock and open", true )
			: new( "Door", "door_front", "Open door", true );
}

/// <summary>Drives a VoidLogic LinearJoint slider (airlock and powered sliding doors).</summary>
public sealed class MapLinearJoint : Component
{
	[Property, Hide] public int LogicIndex { get; set; } = -1;
	[Property, Hide] public bool VaryPosition { get; set; } = true;
	[Property, Hide] public float MinTarget { get; set; }
	[Property, Hide] public float MaxTarget { get; set; }
	[Property, Hide] public bool VaryVelocity { get; set; }
	[Property, Hide] public float MinVelocityX { get; set; }
	[Property, Hide] public float MaxVelocityX { get; set; }

	SliderJoint _joint;
	Rigidbody _body;
	float _applied = float.NaN;
	float _value;
	bool _velocityMode;

	internal void Initialize( SliderJoint joint, bool varyPosition, float minTarget, float maxTarget,
		bool varyVelocity, Vector3 minVelocity, Vector3 maxVelocity )
	{
		VaryPosition = varyPosition;
		MinTarget = minTarget;
		MaxTarget = maxTarget;
		VaryVelocity = varyVelocity;
		MinVelocityX = minVelocity.x;
		MaxVelocityX = maxVelocity.x;
		_joint = joint;
		_applied = float.NaN;
		_value = 0;
		Resolve();
	}

	void Resolve( SliderJoint joint = null )
	{
		_joint = joint ?? GetComponentInChildren<SliderJoint>( true );
		_body ??= Components.Get<Rigidbody>( true ) ?? Components.GetInParent<Rigidbody>( true );
		_applied = float.NaN;
		_velocityMode = false;
		if ( _joint is null ) return;
		Apply();
	}

	protected override void OnStart() => Resolve();

	internal void Bind() => Resolve();

	internal void SetInput( float value )
	{
		_value = value;
		Apply();
	}

	void Wake() 
	{
		if ( _body is not null && _body.IsValid() && _body.Sleeping ) _body.Sleeping = false;
	}

	void Apply()
	{
		if ( _joint is null ) return;
		float fraction = Math.Clamp( _value, 0, 1 );
		if ( VaryVelocity )
		{
			// Unpowered velocity joints return to their rest target; powered they drive at the configured open velocity.
			if ( fraction <= 0.5f )
			{
				bool changed = _velocityMode || float.IsNaN( _applied ) || MathF.Abs( _applied ) > 0.01f || _joint.Motor != SliderJoint.MotorMode.TargetPosition;
				_velocityMode = false;
				if ( changed )
				{
					_joint.Motor = SliderJoint.MotorMode.TargetPosition;
					_joint.Frequency = 2.5f;
					_joint.DampingRatio = 1.0f;
					_joint.TargetPosition = 0f;
					_applied = 0f;
					Wake();
				}
				return;
			}
			float velocity = MaxVelocityX * Space.Scale;
			if ( MathF.Abs( velocity ) < 0.001f ) velocity = MinVelocityX * Space.Scale;
			if ( !_velocityMode || float.IsNaN( _applied ) || MathF.Abs( _applied - velocity ) > 0.01f )
			{
				_velocityMode = true;
				_joint.MaxForce = 1e7f;
				_joint.Motor = SliderJoint.MotorMode.TargetVelocity;
				_joint.TargetVelocity = velocity;
				_applied = velocity;
				Wake();
			}
			return;
		}
		float target = (VaryPosition ? MinTarget + (MaxTarget - MinTarget) * fraction : MinTarget) * Space.Scale;
		if ( float.IsNaN( _applied ) || MathF.Abs( target - _applied ) > 0.01f )
		{
			_joint.Motor = SliderJoint.MotorMode.TargetPosition;
			_joint.Frequency = 2.5f;
			_joint.DampingRatio = 1.0f;
			_joint.TargetPosition = target;
			_applied = target;
			Wake();
		}
	}

	public float TargetPosition => _applied;
}
