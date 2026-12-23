using Sandbox.Mounting;
using Sandbox.Npcs;
using Sandbox.Npcs.Layers;
using Sandbox.Npcs.Schedules;

namespace Unity.Bonelab;

/// <summary>
/// Basic Null Body enemy: stands on its feet and idles, has health/hit detection through the sandbox NPC stack,
/// and turns into its physics ragdoll when killed or knocked down. Walking/active locomotion isn't wired yet.
/// </summary>
public sealed class NullBodyNpc : BaseNpc
{
	public override string Faction => Factions.Enemy;

	protected override BaseSchedule SelectSchedule() => GetSchedule<IdleSchedule>();

	protected override void SetupRelationships()
	{
		base.SetupRelationships();
	}
}

/// <summary>
/// Loads a mounted BONELAB character model for a prefab and gives its carried ModelPhysics ragdoll the model too.
/// Works like the HL2 mount's MountedModel so prefabs can be built before models are loaded.
/// </summary>
public sealed class BonelabMountedModel : Component
{
	[Property] public string MountName { get; set; } = "bonelab";
	[Property] public string ModelPath { get; set; } = "characters/char_voidNullmen";
	[Property] public string Animation { get; set; } = "IdleForBlend";
	[Property] public SkinnedModelRenderer Renderer { get; set; }

	protected override void OnAwake() => LoadModel();

	async void LoadModel()
	{
		if ( !Renderer.IsValid() || string.IsNullOrEmpty( ModelPath ) ) return;
		try
		{
			var model = await Model.LoadAsync( $"mount://{MountName}/{ModelPath}.vmdl" );
			if ( !IsValid || !Renderer.IsValid() || model is null || !model.IsValid() ) return;
			Renderer.Model = model;
			PlayAnimation( model );
			if ( GetComponentInParent<BaseNpc>( true ) is { } npc && npc.Renderer == Renderer )
				AssignNpcPhysics( npc, model );
			Renderer.Enabled = true;
		}
		catch ( Exception e )
		{
			Log.Warning( $"[BONELAB] Could not load NPC model {ModelPath}: {e.Message}" );
		}
	}

	void PlayAnimation( Model model )
	{
		if ( model.AnimationCount == 0 || !Renderer.IsValid() ) return;
		var name = Animation;
		if ( string.IsNullOrWhiteSpace( name ) || !model.AnimationNames.Contains( name, StringComparer.OrdinalIgnoreCase ) )
			name = model.AnimationNames.FirstOrDefault( n => string.Equals( n, "IdleForBlend", StringComparison.OrdinalIgnoreCase ) )
				?? model.AnimationNames.FirstOrDefault( n => n.StartsWith( "Idle", StringComparison.OrdinalIgnoreCase ) )
				?? model.AnimationNames[0];
		Renderer.Sequence.Name = name;
		Renderer.Sequence.Looping = true;
	}

	static void AssignNpcPhysics( BaseNpc npc, Model model )
	{
		foreach ( var physics in npc.Renderer.GetComponents<ModelPhysics>( true ) )
		{
			if ( physics.Renderer == npc.Renderer )
				physics.Model = model;
		}

		if ( npc.GetComponent<Rigidbody>( true ) is not { } body || model.Physics?.Parts is not { Count: > 0 } parts ) return;
		var mass = parts.Sum( part => part.Mass );
		if ( float.IsFinite( mass ) && mass > 0 ) body.MassOverride = mass;
	}
}

/// <summary>Builds the spawnable Null Body NPC prefab at mount://bonelab/entities/npcs/nullbody.prefab.</summary>
internal sealed class NullBodyNpcPrefabLoader : ResourceLoader<GameMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", "Null Body" )
			.WithMetadata( "Description", "BONELAB Null Body NPC." )
			.WithMetadata( "Group", Host.Title )
			.WithMetadata( "PreviewModel", "mount://bonelab/characters/char_voidNullmen.vmdl" )
			.WithMetadata( "PreviewSequence", "IdleForBlend" );

		using ( builder.Scope() )
		{
			var root = new GameObject();
			root.Scene.Enabled = false;
			Build( root );
		}

		prefab = builder.Create() ?? throw new InvalidOperationException( $"{Path}: could not create the prefab." );
		return prefab;
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}

	static void Build( GameObject root )
	{
		root.Name = "Null Body";
		root.Tags.Add( "npc" );

		root.AddComponent<AnimationLayer>();
		root.AddComponent<SpeechLayer>();
		var senses = root.AddComponent<SensesLayer>();
		senses.FieldOfView = 300;
		senses.HearingRange = 1200;
		senses.SightRange = 2048;

		var body = root.AddComponent<Rigidbody>();
		body.AngularDamping = 2;
		body.LinearDamping = 0.5f;
		body.EnableImpactDamage = false;
		body.Locking = new() { Pitch = true, Roll = true };
		body.MotionEnabled = false;

		var npc = root.AddComponent<NullBodyNpc>();
		npc.DisplayName = "Null Body";
		npc.EyeHeight = 62f;

		var model = new GameObject( root, true, "model" );
		var renderer = model.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.CreateAttachments = true;
		renderer.CreateBoneObjects = true;
		renderer.Sequence.Blending = true;
		renderer.Enabled = false;

		var mounted = model.AddComponent<BonelabMountedModel>();
		mounted.MountName = "bonelab";
		mounted.ModelPath = "characters/char_voidNullmen";
		mounted.Animation = "IdleForBlend";
		mounted.Renderer = renderer;
		npc.Renderer = renderer;

		var hitboxes = model.AddComponent<ModelHitboxes>();
		hitboxes.Renderer = renderer;
		hitboxes.Target = root;

		var collider = new GameObject( root, true, "collider" );
		collider.Tags.Add( "playercontroller" );
		var box = collider.AddComponent<BoxCollider>();
		box.Center = Vector3.Up * 35f;
		box.Scale = new Vector3( 28f, 28f, 70f );
	}
}
