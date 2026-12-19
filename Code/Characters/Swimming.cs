using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Characters;

/// <summary>
/// Swimming in a Crysis level's sea, for everyone who plays.
/// <para>
/// The engine's own swimming only works inside the part of an open sea it simulates, a square about a hundred and thirty
/// thousand inches wide round the middle of the level, and a Crysis island is wider than that: most of its shores lie
/// outside. So a patch of water goes with each player, its top at the sea's surface, for the engine's swimming to find.
/// </para>
/// <para>
/// In the water the swimmer floats up to the surface unless diving, as in the game, and hears the game's own swimming
/// sounds (sounds/physics/physics_player_swimming) and, with the head under, its underwater ambience. Wearing the suit,
/// the weapon is put away and the game's bare arms swim (objects/weapons/us/nw/nw_arms_fp.chr, with the moves that
/// scripts/entities/items/xml/fists.xml names for swimming).
/// </para>
/// </summary>
public sealed class Swimming : GameObjectSystem
{
	const string SwimBank = "sounds/physics/physics_player_swimming";
	const string UnderwaterBank = "sounds/environment/environment_underwater";
	const string ArmsFile = "objects/weapons/us/nw/nw_arms_fp.chr";
	const string SuitArmsFile = "objects/weapons/arms_global/arms_nanosuit_us.chr";

	/// <summary>How far the eyes sit above the surface when floating.</summary>
	public static float FloatEyeHeight { get; set; } = 6f;

	/// <summary>How far each player's patch of water reaches round them, in inches.</summary>
	public static float PatchSize { get; set; } = 6000f;

	sealed class Swimmer
	{
		public GameObject Water;
		public BoxCollider Box;
		public bool Was;
		public bool Under;
		public RealTimeSince SinceStroke;
		public SoundHandle Ambience;
		public GameObject Arms;
		public BaseInventoryItem PutAway;
	}

	readonly Dictionary<PlayerController, Swimmer> _swimmers = new();

	public Swimming( Scene scene ) : base( scene )
	{
		Listen( Stage.StartFixedUpdate, 10, Follow, "Crysis swim water" );
		Listen( Stage.FinishUpdate, 10, Feel, "Crysis swimming" );
	}

	/// <summary>The level's sea: the open water a Crysis level was given.</summary>
	WaterBody Sea() => Scene.GetAllComponents<WaterBody>().FirstOrDefault( x => x.Ocean && x.Active && x.GameObject.Tags.Has( "crysis_level" ) );

	void Follow()
	{
		if ( GameMount.Current is null ) return;
		var sea = Sea();

		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			if ( player.IsProxy ) continue;
			if ( !_swimmers.TryGetValue( player, out var swimmer ) ) _swimmers[player] = swimmer = new Swimmer();

			if ( !sea.IsValid() )
			{
				if ( swimmer.Water.IsValid() ) swimmer.Water.Enabled = false;
				continue;
			}

			if ( !swimmer.Water.IsValid() )
			{
				swimmer.Water = new GameObject( false, "Crysis swim water" );
				swimmer.Water.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked | GameObjectFlags.Hidden;
				swimmer.Water.Tags.Add( "water" );
				swimmer.Box = swimmer.Water.AddComponent<BoxCollider>();
				swimmer.Box.IsTrigger = true;
			}

			float surface = sea.WorldPosition.z;
			swimmer.Water.WorldPosition = player.WorldPosition.WithZ( surface );
			swimmer.Box.Scale = new Vector3( PatchSize, PatchSize, sea.Depth );
			swimmer.Box.Center = new Vector3( 0f, 0f, -sea.Depth * 0.5f );
			if ( !swimmer.Water.Enabled ) swimmer.Water.Enabled = true;

			Float( player, surface );
		}
	}

	/// <summary>Up to the surface, as the game's swimmer floats, unless diving or climbing out.</summary>
	static void Float( PlayerController player, float surface )
	{
		if ( !player.IsSwimming ) return;
		var mode = player.Components.Get<Sandbox.Movement.MoveModeSwim>( FindMode.EverythingInSelfAndDescendants );
		if ( mode.IsValid() && mode.IsExitingWater ) return;
		var body = player.Components.Get<Rigidbody>();
		if ( !body.IsValid() ) return;

		// Diving: crouching, or swimming on while looking down.
		bool diving = Input.Down( "Duck" ) || ( Input.AnalogMove.x > 0.1f && player.EyeAngles.pitch > 25f );
		if ( diving || Input.Down( "Jump" ) ) return;

		float eye = player.EyePosition.z;
		float wanted = Math.Clamp( ( surface + FloatEyeHeight - eye ) * 2.5f, -60f, 140f );
		var velocity = body.Velocity;
		body.Velocity = velocity.WithZ( MathX.Lerp( velocity.z, wanted, 0.15f ) );
	}

	void Feel()
	{
		var mount = GameMount.Current;
		if ( mount is null || Application.IsDedicatedServer ) return;
		var sea = Sea();

		foreach ( var (player, swimmer) in _swimmers.ToList() )
		{
			if ( !player.IsValid() )
			{
				Forget( swimmer );
				_swimmers.Remove( player );
				continue;
			}

			bool swimming = sea.IsValid() && player.IsSwimming;
			float surface = sea.IsValid() ? sea.WorldPosition.z : 0f;
			bool under = sea.IsValid() && player.EyePosition.z < surface - 2f;
			var speed = player.Velocity.WithZ( 0f ).Length;

			// Going in: a deep fall or a slight one, by how fast.
			if ( swimming && !swimmer.Was )
			{
				float falling = -player.Velocity.z;
				Play( SwimBank, falling > 400f ? "dive_in_fast_0" + ( Random.Shared.Next( 2 ) == 0 ? "1" : "3" )
					: falling > 150f ? "bodyfall_waterdeep_01" : "bodyfall_waterslight_0" + Random.Shared.Next( 1, 3 ), player.WorldPosition, 0.8f );
				swimmer.SinceStroke = 0f;
			}

			// Strokes while moving, a slower paddle while still.
			if ( swimming && !player.IsOnGround )
			{
				bool moving = speed > 40f;
				float every = moving ? Math.Clamp( 90f / MathF.Max( speed, 1f ) * 1.6f, 0.7f, 1.4f ) : 2.6f;
				if ( swimmer.SinceStroke > every )
				{
					swimmer.SinceStroke = 0f;
					string name = under ? "swim_underwater_0" + Random.Shared.Next( 1, 4 )
						: moving ? "swim_0" + new[] { 1, 2, 5 }[Random.Shared.Next( 3 )]
						: "swim_idle_0" + Random.Shared.Next( 1, 4 );
					Play( SwimBank, name, player.WorldPosition, moving ? 0.6f : 0.4f );
				}
			}

			// The sea's own hum with the head under, gone again on surfacing.
			if ( under && ( !swimmer.Ambience.IsValid() || swimmer.Ambience.IsStopped || swimmer.Ambience.Finished ) )
			{
				swimmer.Ambience = Play( UnderwaterBank, "ambience_underwater_loop_02", player.WorldPosition, 0.6f, true );
			}
			else if ( !under && swimmer.Ambience.IsValid() )
			{
				swimmer.Ambience.Stop( 0.3f );
				swimmer.Ambience = null;
			}
			if ( under && !swimmer.Under ) Play( SwimBank, "underwater_feedback_0" + Random.Shared.Next( 1, 4 ), player.WorldPosition, 0.5f );

			// The suit's swimming arms; without the suit the engine's own swimming stays as it is.
			var suit = Suit.ExoSuit.Of( player.GameObject );
			bool arms = swimming && suit.IsValid() && suit.Carried is null && !player.Components.Get<Sandbox.Movement.MoveModeSwim>( FindMode.EverythingInSelfAndDescendants ).IsExitingWater;
			if ( arms && !swimmer.Arms.IsValid() ) ShowArms( player, swimmer );
			else if ( !arms && swimmer.Arms.IsValid() ) HideArms( player, swimmer );

			swimmer.Was = swimming;
			swimmer.Under = under;
		}
	}

	void ShowArms( PlayerController player, Swimmer swimmer )
	{
		var mount = GameMount.Current;
		if ( mount is null || !mount.FileExists( ArmsFile ) ) return;
		var model = Model.Load( mount.AssetPath( GameMount.ModelPath( ArmsFile ) ) );
		if ( !model.IsValid() || model.IsError || model.AnimationCount == 0 ) return;

		var inventory = player.GameObject.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants );
		if ( inventory.IsValid() )
		{
			swimmer.PutAway = inventory.ActiveItem;
			if ( swimmer.PutAway.IsValid() ) inventory.ForceHolster();
		}

		swimmer.Arms = new GameObject( true, "Swimming arms" );
		swimmer.Arms.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;
		swimmer.Arms.Tags.Add( "viewmodel" );
		var renderer = swimmer.Arms.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		// The bare-hands file is only the bones the moves are made for: its one mesh is a placeholder, dressed in
		// nothing to see. The suit's arms ride those bones, as they ride a weapon's.
		renderer.MaterialOverride = mount.CreateTintMaterial( "swim_hands_unseen", Color.Black, 0f );
		swimmer.Arms.AddComponent<SwimArms>().Player = player;
		if ( mount.FileExists( SuitArmsFile ) && Model.Load( mount.AssetPath( GameMount.ModelPath( SuitArmsFile ) ) ) is { } armsModel
			&& armsModel.IsValid() && !armsModel.IsError && armsModel.BoneCount > 0 )
		{
			var arms = new GameObject( swimmer.Arms, true, "Arms" );
			var armsRenderer = arms.AddComponent<SkinnedModelRenderer>();
			armsRenderer.Model = armsModel;
			armsRenderer.UseAnimGraph = false;
			armsRenderer.BoneMergeTarget = renderer;
			armsRenderer.RenderOptions.Game = false;
			armsRenderer.RenderOptions.Overlay = true;
			armsRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			arms.AddComponent<Suit.ArmsLook>().File = SuitArmsFile;
		}
		// The arms' look follows the suit's mode through the wearer, as a held weapon's do.
		swimmer.Arms.SetParent( player.GameObject, true );
	}

	static void HideArms( PlayerController player, Swimmer swimmer )
	{
		swimmer.Arms?.Destroy();
		swimmer.Arms = null;

		var inventory = player.IsValid() ? player.GameObject.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants ) : null;
		if ( inventory.IsValid() && swimmer.PutAway.IsValid() && inventory.Items.Contains( swimmer.PutAway ) && !inventory.ActiveItem.IsValid() )
			inventory.Switch( swimmer.PutAway, false );
		swimmer.PutAway = null;
	}

	static void Forget( Swimmer swimmer )
	{
		swimmer.Water?.Destroy();
		swimmer.Arms?.Destroy();
		if ( swimmer.Ambience.IsValid() ) swimmer.Ambience.Stop( 0.1f );
	}

	static SoundHandle Play( string bank, string name, Vector3 at, float volume, bool local = false )
	{
		var mount = GameMount.Current;
		if ( mount is null || mount.FindBank( bank ) is null ) return null;
		var file = SoundFile.Load( mount.AssetPath( $"{bank}/{name}.vsnd" ) );
		if ( !file.IsValid() ) return null;
		var handle = Sound.PlayFile( file, volume );
		if ( !handle.IsValid() ) return null;
		if ( local )
		{
			handle.ListenLocal = true;
			handle.Position = Vector3.Forward * 10f;
		}
		else handle.Position = at;
		return handle;
	}
}

/// <summary>
/// The suit's bare arms while swimming: kept at the eye, playing the move fists.xml gives for what the swimmer is doing
/// (swim_idle, swim_forward, speed_swim, swim_backward, and their underwater kinds).
/// </summary>
public sealed class SwimArms : Component
{
	public PlayerController Player { get; set; }

	string _playing;

	protected override void OnPreRender()
	{
		var camera = Scene.Camera;
		if ( camera is null || !Player.IsValid() ) return;
		WorldPosition = camera.WorldPosition;
		WorldRotation = camera.WorldRotation;

		var renderer = Components.Get<SkinnedModelRenderer>();
		if ( !renderer.IsValid() || renderer.Sequence is null ) return;

		var sea = Scene.GetAllComponents<WaterBody>().FirstOrDefault( x => x.Ocean && x.Active );
		bool under = sea.IsValid() && Player.EyePosition.z < sea.WorldPosition.z - 2f;
		var flat = Player.Velocity.WithZ( 0f );
		float speed = flat.Length;
		bool back = speed > 30f && Vector3.Dot( flat, Player.EyeAngles.WithPitch( 0f ).ToRotation().Forward ) < 0f;
		var suit = Suit.ExoSuit.Of( Player.GameObject );
		bool sprint = speed > 30f && !under && ( Input.Down( "Run" ) || ( suit.IsValid() && suit.Mode == Suit.SuitMode.Dash ) );

		string move = back ? "swim_underwater_nw_backward_01"
			: speed > 30f ? ( under ? "swim_underwater_nw_forward_01" : sprint ? "speed_swim_01" : "swim_nw_forward_02" )
			: under ? "swim_idleunderwater_nw_01" : "swim_idle_nw_01";
		if ( move == _playing ) return;

		var model = renderer.Model;
		var name = Enumerable.Range( 0, model.AnimationCount ).Select( model.GetAnimationName )
			.FirstOrDefault( x => x.Equals( move, StringComparison.OrdinalIgnoreCase ) );
		if ( name is null ) return;
		renderer.Sequence.Name = name;
		renderer.Sequence.Looping = true;
		renderer.Sequence.PlaybackRate = 1f;
		_playing = move;
	}
}
