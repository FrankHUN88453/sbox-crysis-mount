using System;
using System.Linq;
using Sandbox;
using Sandbox.Npcs;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The off hand as the game draws it holding someone (scripts/entities/items/xml/offhand.xml, its pickup kind for
	/// people): the left arm of the grenade hand, which carries the pick_up_npc, idle_npc, throw_npc and drop_npc moves.
	/// </summary>
	const string GrabHandFile = "objects/weapons/us/frag_grenade/frag_grenade_left_fp.chr";
	const string GrabArmsFile = "objects/weapons/arms_global/arms_nanosuit_us.chr";

	/// <summary>The off hand's fire mode for throwing people (offhand.xml, ThrowNPC): its wait before letting go and its strength.</summary>
	const float ThrowDelay = 0.30f;
	const float ThrowStrength = 1.8f;

	/// <summary>How close a soldier has to be to take by the throat, in metres.</summary>
	const float GrabReach = 2f;

	BaseNpc _held;
	Rigidbody _heldBody;
	Collider _heldSolid;
	readonly System.Collections.Generic.List<ModelRenderer> _heldParts = new();

	static bool InHeldModel( GameObject thing )
	{
		for ( var at = thing; at is not null; at = at.Parent )
			if ( at.Name.Equals( "Held model", StringComparison.OrdinalIgnoreCase ) || at.Name.Equals( "held", StringComparison.OrdinalIgnoreCase ) ) return true;
		return false;
	}

	BaseInventoryItem _weaponBeforeGrab;
	RealTimeSince _heldSince;
	GameObject _grabHand;
	SkinnedModelRenderer _grabHandRenderer;
	TimeUntil _grabHandGone;
	TimeUntil _letGoAt;
	Vector3 _letGoWay;
	bool _lettingGo;

	/// <summary>Someone held by the throat right now.</summary>
	public BaseNpc Held => _held.IsValid() ? _held : null;

	/// <summary>Whether this wearer can take hold of someone: alive, close, and nobody held already.</summary>
	public bool CanGrab( BaseNpc npc )
	{
		if ( !npc.IsValid() || _held.IsValid() || !_player.IsValid() ) return false;
		if ( npc.Health <= 0f || npc.PhysicsCarrier.IsValid() ) return false;
		var neck = npc.WorldPosition + Vector3.Up * npc.EyeHeight * 0.9f;
		return _player.EyePosition.Distance( neck ) <= GrabReach * GameMount.Scale + 16f;
	}

	/// <summary>Take someone by the throat with the off hand, as the game's suit does: the weapon goes away meanwhile.</summary>
	public bool Grab( BaseNpc npc )
	{
		if ( !CanGrab( npc ) || _carried.IsValid() ) return false;

		_held = npc;
		_heldBody = npc.GetComponent<Rigidbody>();
		_heldSolid = npc.GetComponentInChildren<Collider>();
		_heldSince = 0f;
		_lettingGo = false;
		npc.StartCarry( _player.GameObject );

		// Held up, the soldier struggles and kicks; it doesn't push the one who holds it.
		if ( _heldSolid.IsValid() ) _heldSolid.Enabled = false;
		if ( _heldBody.IsValid() ) _heldBody.Gravity = false;
		var animator = npc.GetComponent<Characters.CharacterAnimator>();
		if ( animator.IsValid() ) animator.Hold = "grabbed";

		// Held by the throat, the soldier has both hands at the grip on its neck: what it carried in them (its gun,
		// drawn as a model of its own riding the hand) is not shown meanwhile.
		_heldParts.Clear();
		foreach ( var part in npc.GameObject.Components.GetAll<ModelRenderer>( FindMode.EnabledInSelfAndDescendants ) )
		{
			// A gun rides a bone of the body: it is told from the body's own parts (its eyes and gear among them) by the
			// name its model is kept under.
			if ( !InHeldModel( part.GameObject ) ) continue;
			part.Enabled = false;
			_heldParts.Add( part );
		}

		var inventory = _player.GameObject.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants );
		if ( inventory.IsValid() )
		{
			_weaponBeforeGrab = inventory.ActiveItem;
			if ( _weaponBeforeGrab.IsValid() ) inventory.ForceHolster();
		}

		ShowGrabHand( "pick_up_npc", "idle_npc" );
		PlaySound( $"physics/physics_combined/grab_onto_0{Random.Shared.Next( 1, 4 )}", 0.8f );
		return true;
	}

	/// <summary>
	/// The held soldier, each frame: fire throws, use lets go, both with the hand's own move first. Strength mode
	/// throws much further, for some energy.
	/// </summary>
	void UpdateGrab()
	{
		if ( _grabHand.IsValid() && !Holding && _grabHandGone ) RemoveGrabHand();
		if ( _held is null ) return;

		if ( !_held.IsValid() || _held.Health <= 0f || !_player.IsValid() )
		{
			LetGo( Vector3.Zero, false );
			return;
		}

		if ( _lettingGo )
		{
			if ( _letGoAt ) LetGo( _letGoWay, true );
			return;
		}

		if ( _heldSince < 0.4f || _menuOpen ) return;

		if ( Input.Pressed( "attack1" ) )
		{
			var eye = _player.EyeTransform.Rotation;
			float speed = 7f * ThrowStrength / 1.8f;
			if ( Mode == SuitMode.Force && Spend( 20f ) > 0f ) speed *= 2f;
			_letGoWay = ( eye.Forward + Vector3.Up * 0.2f ).Normal * speed * GameMount.Scale;
			_letGoAt = ThrowDelay;
			_lettingGo = true;
			PlayGrabHand( "throw_npc" );
			if ( Mode == SuitMode.Force ) PlaySound( Bank + "suit_grab_vs_throw", 0.8f );
		}
		else if ( Input.Pressed( "use" ) )
		{
			_letGoWay = _player.EyeTransform.Rotation.Forward.WithZ( 0f ).Normal * 1.5f * GameMount.Scale;
			_letGoAt = 0.15f;
			_lettingGo = true;
			PlayGrabHand( "drop_npc" );
		}
	}

	/// <summary>
	/// Where the held soldier's neck is: an arm's length out, a little to the left and below the eye, turning with the
	/// look but not up or down past what an arm reaches.
	/// </summary>
	/// <summary>
	/// How far the held soldier is turned from facing the one holding it: the off hand comes at the neck from the left,
	/// and turned so, the neck is met side-on enough for the hand to close round it.
	/// </summary>
	public static float GrabTurn = 20f;

	/// <summary>
	/// How far the middle of the neck is behind the point the hand closes round: the thumb and the front of the hand
	/// lie on the throat, and the fingers going round it are hidden behind the neck.
	/// </summary>
	public static float ThroatDepth = 3f;

	/// <summary>Where along the neck the palm closes: from the neck bone at its foot (0) to the head's bone (1).</summary>
	public static float ThroatHeight = 0.55f;

	Vector3 GripPoint()
	{
		var eye = _player.EyeTransform;
		var look = eye.Rotation.Angles();
		var level = Rotation.From( Math.Clamp( look.pitch, -25f, 35f ), look.yaw, 0f );
		return eye.Position + level.Forward * 40f + level.Left * 5f + level.Down * 13f;
	}

	/// <summary>
	/// Hold the soldier with its neck in the off hand, facing the wearer. It is carried as it is placed, not pushed,
	/// so knocking it against a wall while held does it no harm.
	/// </summary>
	void HoldGrabbed()
	{
		if ( !_held.IsValid() || !_player.IsValid() ) return;

		var face = Rotation.FromYaw( _player.EyeTransform.Rotation.Angles().yaw + 180f + GrabTurn );
		var renderer = _held.Renderer;
		// The throat: up the neck, between the neck bone at its foot and the head's bone at its top.
		var throatOffset = Vector3.Up * _held.EyeHeight * 0.9f;
		if ( renderer.IsValid() && renderer.TryGetBoneTransform( "bip01 neck", out var neck ) )
		{
			var throat = renderer.TryGetBoneTransform( "bip01 head", out var head ) ? Vector3.Lerp( neck.Position, head.Position, ThroatHeight ) : neck.Position;
			throatOffset = throat - _held.WorldPosition;
		}

		if ( _heldBody.IsValid() ) { _heldBody.MotionEnabled = false; _heldBody.Velocity = 0f; }
		// The bones run through the middle of the neck, as does the point the hand closes round.
		_held.WorldPosition = GripPoint() + face.Backward * ThroatDepth - throatOffset;
		_held.WorldRotation = face;
		// The body turns on its own towards where the soldier last looked: held, it faces the one holding it.
		if ( renderer.IsValid() ) renderer.WorldRotation = face;
	}

	/// <summary>Let go of the held soldier: thrown, set down, or because it is no longer there to hold.</summary>
	void LetGo( Vector3 velocity, bool launch )
	{
		var npc = _held;
		_held = null;
		_lettingGo = false;

		if ( npc.IsValid() )
		{
			var animator = npc.GetComponent<Characters.CharacterAnimator>();
			if ( animator.IsValid() ) animator.Hold = null;
			if ( _heldSolid.IsValid() ) _heldSolid.Enabled = true;
			foreach ( var part in _heldParts ) if ( part.IsValid() ) part.Enabled = true;
			_heldParts.Clear();
			if ( _heldBody.IsValid() ) { _heldBody.Gravity = true; _heldBody.MotionEnabled = true; }
			npc.StopCarry( _player.IsValid() ? _player.GameObject : GameObject );
			if ( launch && velocity.Length > 1f && npc.Health > 0f )
			{
				npc.Launch( velocity );
				// Carried as placed, the body had no speed of its own: it leaves the hand at the throw's.
				if ( _heldBody.IsValid() ) _heldBody.Velocity = velocity;
			}
		}

		_heldBody = null;
		_heldSolid = null;

		var inventory = _player.IsValid() ? _player.GameObject.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants ) : null;
		if ( inventory.IsValid() && _weaponBeforeGrab.IsValid() && inventory.Items.Contains( _weaponBeforeGrab ) && !inventory.ActiveItem.IsValid() )
			inventory.Switch( _weaponBeforeGrab, false );
		_weaponBeforeGrab = null;

		// The hand finishes its move, then goes.
		_grabHandGone = 0.5f;
		if ( !launch ) RemoveGrabHand();
	}

	void ShowGrabHand( string first, string then, float rate = 1f )
	{
		RemoveGrabHand();
		_carryReachWeight = 0f;
		var mount = GameMount.Current;
		if ( mount is null || !mount.FileExists( GrabHandFile ) ) return;

		var model = Model.Load( mount.AssetPath( GameMount.ModelPath( GrabHandFile ) ) );
		if ( !model.IsValid() || model.IsError || model.AnimationCount == 0 ) return;

		_grabHand = new GameObject( true, "Grab hand" );
		_grabHand.Flags |= GameObjectFlags.NotNetworked;
		_grabHand.Tags.Add( "viewmodel" );
		_grabHandRenderer = _grabHand.AddComponent<SkinnedModelRenderer>();
		_grabHandRenderer.Model = model;
		_grabHandRenderer.UseAnimGraph = false;
		// The hand's own mesh is the grenade it otherwise holds: only its bones are wanted, for the arms to ride, so
		// the grenade is dressed in nothing to see. (Not drawing it at all would stop the arms riding it as well.)
		_grabHandRenderer.RenderOptions.Game = false;
		_grabHandRenderer.RenderOptions.Overlay = true;
		_grabHandRenderer.MaterialOverride = mount.CreateTintMaterial( "grab_hand_unseen", Color.Black, 0f );

		if ( mount.FileExists( GrabArmsFile ) )
		{
			var armsModel = Model.Load( mount.AssetPath( GameMount.ModelPath( GrabArmsFile ) ) );
			if ( armsModel.IsValid() && !armsModel.IsError && armsModel.BoneCount > 0 )
			{
				var arms = new GameObject( _grabHand, true, "Arms" );
				var armsRenderer = arms.AddComponent<SkinnedModelRenderer>();
				armsRenderer.Model = armsModel;
				armsRenderer.UseAnimGraph = false;
				armsRenderer.BoneMergeTarget = _grabHandRenderer;
				// Drawn with the world rather than over it: the arm reaches out to what it holds, and the fingers that
				// close round a held soldier's neck go behind it, where the neck and head are to hide them. No shadow
				// of its own, as the game's first person arms cast none.
				armsRenderer.RenderOptions.Game = true;
				armsRenderer.RenderOptions.Overlay = false;
				armsRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;
				arms.AddComponent<ArmsLook>().File = GrabArmsFile;
			}
		}

		PlayGrabHand( first, rate );
		_grabIdle = GrabAnimation( then );
	}

	string _grabIdle;

	/// <summary>The hand's animation whose name starts with the given move: the left hand's, standing.</summary>
	string GrabAnimation( string move )
	{
		var model = _grabHandRenderer.IsValid() ? _grabHandRenderer.Model : null;
		if ( model is null ) return null;
		return Enumerable.Range( 0, model.AnimationCount ).Select( model.GetAnimationName )
			.Where( x => x.StartsWith( move, StringComparison.OrdinalIgnoreCase ) )
			.OrderBy( x => x.Length ).FirstOrDefault();
	}

	/// <summary>Play one of the hand's moves once, at the pace the game's offhand.xml gives it.</summary>
	void PlayGrabHand( string move, float rate = 1f )
	{
		var name = GrabAnimation( move );
		if ( name is null || _grabHandRenderer.Sequence is null ) return;
		_grabHandRenderer.Sequence.Name = name;
		_grabHandRenderer.Sequence.Looping = false;
		_grabHandRenderer.Sequence.Time = 0f;
		_grabHandRenderer.Sequence.PlaybackRate = rate;
		_grabHandRate = rate;
		_grabHandStarted = 0f;
		_grabHandMove = name;
	}

	float _carryReachWeight;
	RealTimeSince _grabHandStarted;
	string _grabHandMove;
	float _grabHandRate = 1f;

	/// <summary>How long the hand's move now playing lasts, at its pace.</summary>
	float GrabMoveLength => _grabHandRenderer?.Sequence is { } s ? s.Duration / MathF.Max( _grabHandRate, 0.05f ) : 0f;

	void RemoveGrabHand()
	{
		_grabHand?.Destroy();
		_grabHand = null;
		_grabHandRenderer = null;
		_grabHandMove = null;
	}

	/// <summary>The hand stays at the eye as the game's first person models do; after taking hold it rests in its hold.</summary>
	protected override void OnPreRender()
	{
		KeepFigureHidden();
		LeanWithLook();
		FollowWithLegs();
		if ( !_grabHand.IsValid() || Scene.Camera is null ) return;

		// The hand stays with the eye as the game's first person models do; holding someone, it reaches out so its
		// hand closes round the held soldier's throat.
		var view = Scene.Camera.WorldTransform;
		var place = view.Position;
		// The game's move for holding someone has the hand's holding bone where the middle of the neck is, the hand
		// closed round it.
		if ( _held.IsValid() && _player.IsValid() && _grabHandRenderer.TryGetBoneTransform( "item_attachment", out var grip ) )
		{
			var local = _grabHand.WorldTransform.PointToLocal( grip.Position );
			place += ( GripPoint() - ( view.Position + view.Rotation * local ) ).ClampLength( 30f );
		}
		// Carrying, the hold is set out from the eye so the hands are seen; the reaching moves (picking up, throwing,
		// putting down) are left where the game has them, or the shoulder they reach from would come into sight.
		bool resting = _grabIdle is not null && _grabHandMove == _grabIdle;
		_carryReachWeight = _carried.IsValid() && resting ? MathF.Min( _carryReachWeight + Time.Delta * 4f, 1f ) : MathF.Max( _carryReachWeight - Time.Delta * 6f, 0f );
		if ( _carried.IsValid() ) place += view.Rotation * ( _carried.TwoHanded ? CarryReachBoth : CarryReachOne ) * ( _carryReachWeight * _carryReachWeight * ( 3f - 2f * _carryReachWeight ) );
		_grabHand.WorldPosition = place;
		_grabHand.WorldRotation = view.Rotation;

		var sequence = _grabHandRenderer.Sequence;
		if ( Holding && !_lettingGo && _grabIdle is not null && sequence is not null && _grabHandMove != _grabIdle
			&& _grabHandStarted > MathF.Max( GrabMoveLength - 0.05f, 0.1f ) )
		{
			sequence.Name = _grabIdle;
			sequence.Looping = true;
			sequence.PlaybackRate = 1f;
			_grabHandRate = 1f;
			_grabHandMove = _grabIdle;
		}

		HoldGrabbed();
		HoldCarried();
	}
}
