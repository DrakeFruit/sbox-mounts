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
		public string Method;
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
				}
				catch ( Exception e ) when ( e is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException )
				{
					// A script layout we don't know yet; the rest of the map still works.
					Log.Warning( $"[BONELAB] Could not read map logic on {level.Name}: {e.Message}" );
				}
			}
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

		runner.GraphData = EncodeGraph( nodeList, cartIndexByComponent );
		runner.SerializedButtonCount = buttons.Count;
		runner.SerializedCartCount = carts.Count;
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

	static Vector3 WorldPosition( ObjectRef transformRef )
	{
		var go = transformRef.Open().Reference();
		if ( go.IsNull ) return default;
		var node = SceneNode.Read( go );
		return node.World.Transform( default );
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
			for ( int a = 0; a < argCount; a++ )
			{
				r.Int32(); // type
				r.Int32(); // int
				r.String(); // string
				r.Single(); r.Single(); r.Single(); r.Single();
				r.Reference(); // object
			}
			calls.Add( new() { Target = target, Method = method } );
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

	static string EncodeCalls( List<EventCall> calls, Dictionary<ObjectRef, int> cartIndices )
	{
		var sb = new StringBuilder();
		bool first = true;
		foreach ( var call in calls )
		{
			if ( call.Target.IsNull || !cartIndices.TryGetValue( call.Target, out int cart ) || cart < 0 ) continue;
			if ( string.IsNullOrEmpty( call.Method ) || call.Method.AsSpan().IndexOfAny( ",:\t\n" ) >= 0 ) continue;
			if ( !first ) sb.Append( ',' );
			first = false;
			sb.Append( cart ).Append( ':' ).Append( call.Method );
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
			if ( split <= 0 ) continue;
			list.Add( new()
			{
				CartIndex = int.Parse( item.AsSpan( 0, split ), CultureInfo.InvariantCulture ),
				Method = item[(split + 1)..]
			} );
		}
		return list;
	}

	static string EncodeGraph( List<LogicNode> nodes, Dictionary<ObjectRef, int> cartIndices )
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
				case EventAdapterNode adapter:
					sb.Append( "E\t" ).Append( EncodeLinks( adapter.Connections ) )
						.Append( '\t' ).Append( Bits( adapter.LowThreshold ) )
						.Append( '\t' ).Append( Bits( adapter.HighThreshold ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.Updated, cartIndices ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.Rose, cartIndices ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.Held, cartIndices ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.Fell, cartIndices ) )
						.Append( '\t' ).Append( EncodeCalls( adapter.RoseOneShot, cartIndices ) );
					break;
			}
		}
		return sb.ToString();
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

	internal List<MapLogic.LogicNode> Nodes = [];
	internal List<MapButton> Buttons = [];
	internal List<MapCart> Carts = [];

	int frame;
	bool bound;

	public string LastError { get; internal set; }
	public int NodeCount => Nodes.Count;
	public int ButtonCount => Buttons.Count;
	public int CartCount => Carts.Count;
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
		ApplyButtonCollisionRules();
		bound = true;
	}

	internal MapButton GetButton( int index ) => index >= 0 && index < Buttons.Count ? Buttons[index] : null;

	/// <summary>Button bodies slide inside static housings, so keep them from colliding with the level's static physics.</summary>
	void ApplyButtonCollisionRules()
	{
		if ( Scene is null || Buttons.Count == 0 ) return;

		foreach ( var button in Buttons )
			if ( button is not null ) button.GameObject.Tags.Add( "bonelab_button" );

		foreach ( var collider in Scene.GetAll<PhysicsCollider>() )
		{
			if ( collider.Static )
				collider.GameObject.Tags.Add( "bonelab_static" );
		}

		var rules = Scene.PhysicsWorld?.CollisionRules;
		if ( rules is null ) return;
		rules.Pairs ??= [];
		rules.Pairs[("bonelab_static", "bonelab_button")] = Sandbox.Physics.CollisionRules.Result.Ignore;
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
			case "GoForward": GoForward(); break;
			case "GoBackward": GoBackward(); break;
			case "Go": Go(); break;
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
