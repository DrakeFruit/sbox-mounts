using Sandbox.UI;

namespace Cyberpunk2077;

[AttributeUsage( AttributeTargets.Property )]
public sealed class VehicleAppearanceAttribute : Attribute { }

[Title( "Vehicle Appearance" )]
public sealed class VehicleAppearance : Component
{
	[Property, Hide] public string VehicleId { get; set; }
	[Property, Hide, Sync( SyncFlags.FromHost )] public string Selected { get; private set; }
	[Property, Hide] public Transform LeftHand { get; set; }
	[Property, Hide] public Transform RightHand { get; set; }
	[Property, Hide] public Transform GasFoot { get; set; }
	[Property, Hide] public Transform BrakeFoot { get; set; }
	[Property, Hide] public Transform ClutchFoot { get; set; }

	string _requested;
	string _applied;
	VehicleLayout _layout;

	internal VehicleDefinition Definition => VehicleCatalog.All.FirstOrDefault( vehicle => vehicle.Id == VehicleId );
	internal IEnumerable<string> Choices => Definition is { } vehicle
		? VehicleCatalog.GetAppearances( VehicleId ).Prepend( vehicle.Appearance ).Where( x => !string.IsNullOrEmpty( x ) ).Distinct( StringComparer.Ordinal )
		: [];

	internal void CaptureControls()
	{
		Transform Control( string name ) => GameObject.GetAllObjects( true ).FirstOrDefault( o => o.Name == name )?.LocalTransform ?? global::Transform.Zero;
		LeftHand = Control( "Hand L Position" );
		RightHand = Control( "Hand R Position" );
		GasFoot = Control( "Foot Gas" );
		BrakeFoot = Control( "Foot Brake" );
		ClutchFoot = Control( "Foot Clutch" );
	}

	Transform? OriginalControl( string name ) => name switch
	{
		"Hand L Position" => LeftHand,
		"Hand R Position" => RightHand,
		"Foot Gas" => GasFoot,
		"Foot Brake" => BrakeFoot,
		"Foot Clutch" => ClutchFoot,
		_ => null
	};

	[Property, ClientEditable, VehicleAppearanceAttribute, Title( "Appearance" )]
	public string Appearance
	{
		get => _requested ?? Selected ?? Definition?.Appearance;
		set
		{
			if ( !Choices.Contains( value, StringComparer.Ordinal ) ) return;
			if ( !Networking.IsHost )
			{
				_requested = value;
				return;
			}

			// The sandbox inspector's host RPC checks access before setting this
			if ( Definition is not { } vehicle ) return;
			var model = Model.Load( WeaponDefinition.MountPath( vehicle.AppearanceModelPath( value ), "vmdl" ) );
			if ( model is null || model.IsError || VehicleCatalog.Layout( vehicle with { Appearance = value } ) is null ) return;
			Selected = value;
			_requested = null;
		}
	}

	protected override void OnUpdate()
	{
		if ( Definition is not { } vehicle ) return;
		var appearance = Selected ?? vehicle.Appearance;
		if ( appearance == _applied )
		{
			_requested = null;
			return;
		}
		if ( !Choices.Contains( appearance, StringComparer.Ordinal ) ) return;

		var model = Model.Load( WeaponDefinition.MountPath( vehicle.AppearanceModelPath( appearance ), "vmdl" ) );
		var layout = VehicleCatalog.Layout( vehicle with { Appearance = appearance } );
		if ( model is null || model.IsError || layout is null ) return;

		_layout ??= VehicleCatalog.Layout( vehicle );
		if ( _layout is null )
		{
			Model.Load( WeaponDefinition.MountPath( vehicle.ModelPath, "vmdl" ) );
			_layout = VehicleCatalog.Layout( vehicle );
		}
		if ( _layout is null ) return;
		if ( GameObject.GetComponent<SkinnedModelRenderer>( true ) is not { } renderer ) return;

		if ( appearance != vehicle.Appearance || _applied is not null )
			VehicleFitter.Refit( GameObject, VehicleCatalog.Layout( vehicle ), layout, OriginalControl );
		renderer.Model = model;
		if ( GameObject.GetComponent<Prop>( true ) is { } prop ) prop.Model = model;
		if ( GameObject.GetComponent<ModelCollider>( true ) is { } collider ) collider.Model = model;
		_layout = layout;
		_applied = appearance;
		_requested = null;
	}
}

[CustomEditor( typeof( string ), WithAllAttributes = [typeof( VehicleAppearanceAttribute )] )]
public sealed class VehicleAppearanceControl : BaseControl
{
	readonly Label _label;

	public override bool SupportsMultiEdit => true;

	public VehicleAppearanceControl()
	{
		AddClass( "text-field" );
		_label = AddChild<Label>();
	}

	public override void Tick()
	{
		base.Tick();
		_label.Text = Property?.GetValue<string>() ?? "";
	}

	protected override void OnClick( MousePanelEvent e )
	{
		base.OnClick( e );
		var targets = Property?.Parent?.Targets.OfType<VehicleAppearance>().ToArray();
		if ( targets is null || targets.Length == 0 ) return;
		var menu = new Menu();
		foreach ( var choice in targets[0].Choices.Where( choice => targets.All( target => target.Choices.Contains( choice, StringComparer.Ordinal ) ) ) )
			menu.AddOption( choice, "", () => Property.SetValue( choice ) );
		menu.Open( this, Popup.PositionMode.UnderMouse );
	}
}
