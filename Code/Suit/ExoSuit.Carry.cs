using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;

namespace CrysisMount.Suit;

public sealed partial class ExoSuit
{
	/// <summary>
	/// The off hand's fire modes for throwing things (offhand.xml, ThrowObject and ThrowObjectTwoHanded): the wait
	/// before letting go, and the strength.
	/// </summary>
	const float ThrowObjectDelay = 0.38f;
	const float ThrowObjectTwoHandedDelay = 0.15f;
	const float ThrowObjectStrength = 1.5f;

	/// <summary>How fast a thing of ten kilograms leaves the hand, in metres a second, before the strength above.</summary>
	const float ThrowObjectSpeed = 8f;

	/// <summary>
	/// How far the hand rig is set out from the eye while carrying: the carrying moves hold the hands low and close,
	/// and on this engine's view they would be below the screen.
	/// </summary>
	static readonly Vector3 CarryReachOne = new( 12f, 0f, 0f ), CarryReachBoth = new( 14f, 0f, 10f );

	/// <summary>
	/// One-handed, the thing is turned as the game turns it, by the hand's holding bone (item_attachment, which the
	/// model's grab_onehanded_01 helper is made to meet), but that bone sits some way off the hand in the carrying
	/// moves, so it is held in the palm instead: this far from the wrist toward the knuckles of the middle finger.
	/// </summary>
	public static float CarryPalm = 0.75f;

	/// <summary>
	/// Both arms: how far behind the hands the near side of the thing comes, and how far above them its near top may
	/// rise, so that the hands hold it by its near edge rather than reaching into it.
	/// </summary>
	public static float CarryEdgeIn = 3f, CarryTopAbove = 2f;

	Items.Pickable _carried;
	Rigidbody _carriedBody;
	float _carriedMass;
	readonly List<Collider> _carriedSolids = new();

	/// <summary>Something held in the off hand (or both arms) right now.</summary>
	public Items.Pickable Carried => _carried.IsValid() ? _carried : null;

	/// <summary>Whether the off hand is busy: someone by the throat or something in hand.</summary>
	bool Holding => _held.IsValid() || _carried.IsValid();

	/// <summary>Whether this wearer can take the thing up: close, loose, and the hand free.</summary>
	public bool CanPickUp( Items.Pickable thing )
	{
		if ( !thing.IsValid() || Holding || !_player.IsValid() ) return false;
		var body = thing.GetComponent<Rigidbody>();
		if ( !body.IsValid() ) return false;
		var near = thing.GameObject.GetBounds().ClosestPoint( _player.EyePosition );
		return _player.EyePosition.Distance( near ) <= GrabReach * GameMount.Scale;
	}

	/// <summary>Take the thing up, as the game's off hand does: the weapon goes away meanwhile.</summary>
	public bool PickUp( Items.Pickable thing )
	{
		if ( !CanPickUp( thing ) ) return false;

		_carried = thing;
		_carriedBody = thing.GetComponent<Rigidbody>();
		_heldSince = 0f;
		_lettingGo = false;

		// Carried, it goes where the hand goes, through nothing and pushing nothing.
		_carriedSolids.Clear();
		foreach ( var solid in thing.GameObject.Components.GetAll<Collider>( FindMode.EnabledInSelfAndDescendants ) )
		{
			solid.Enabled = false;
			_carriedSolids.Add( solid );
		}
		// Its weight is read while it is still a moving body: held still, the body reports none.
		_carriedMass = _carriedBody.IsValid() ? MathF.Max( _carriedBody.MassOverride > 0f ? _carriedBody.MassOverride : _carriedBody.Mass, 0.1f ) : thing.Mass;
		if ( _carriedBody.IsValid() ) _carriedBody.MotionEnabled = false;

		var inventory = _player.GameObject.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants );
		if ( inventory.IsValid() )
		{
			_weaponBeforeGrab = inventory.ActiveItem;
			if ( _weaponBeforeGrab.IsValid() ) inventory.ForceHolster();
		}

		// The game's offhand.xml: pickup_object (both arms) at its own pace, pickup_object_left at 0.85 of it.
		if ( thing.TwoHanded ) ShowGrabHand( "pick_up_item_0", "idle_item_0" );
		else ShowGrabHand( "pick_up_item_left", "idle_item_left", 0.85f );

		// The thing stays where it lies until the hand has come down to it, then rides up with it.
		_carryFrom = thing.GameObject.WorldTransform;
		_carryReach = MathF.Max( GrabMoveLength * CarryReachShare, 0.05f );
		PlaySound( $"physics/physics_combined/grab_onto_0{Random.Shared.Next( 1, 4 )}", 0.6f );
		return true;
	}

	/// <summary>
	/// The thing in hand, each frame: fire throws, use puts it down, both with the hand's own move first. Strength
	/// mode throws much harder, for some energy. Heavier things go less far.
	/// </summary>
	void UpdateCarry()
	{
		if ( _carried is null ) return;

		if ( !_carried.IsValid() || !_player.IsValid() )
		{
			PutDown( Vector3.Zero );
			return;
		}

		if ( _lettingGo )
		{
			if ( _letGoAt ) PutDown( _letGoWay );
			return;
		}

		// Nothing is thrown before it is in the hand.
		if ( _heldSince < _carryReach + CarryLiftTime || _menuOpen ) return;

		if ( Input.Pressed( "attack1" ) )
		{
			float speed = ThrowObjectSpeed * ThrowObjectStrength * Math.Clamp( MathF.Sqrt( 10f / _carriedMass ), 0.35f, 1.6f );
			if ( Mode == SuitMode.Force && Spend( 20f ) > 0f ) speed *= 2f;
			_letGoWay = ( _player.EyeTransform.Rotation.Forward + Vector3.Up * 0.1f ).Normal * speed * GameMount.Scale;
			_letGoAt = _carried.TwoHanded ? ThrowObjectTwoHandedDelay : ThrowObjectDelay;
			_lettingGo = true;
			PlayGrabHand( _carried.TwoHanded ? "throw_item_0" : "throw_item_left" );
			if ( Mode == SuitMode.Force ) PlaySound( Bank + "suit_grab_vs_throw", 0.8f );
		}
		else if ( Input.Pressed( "use" ) )
		{
			_letGoWay = _player.EyeTransform.Rotation.Forward.WithZ( 0f ).Normal * 0.5f * GameMount.Scale;
			_letGoAt = 0.15f;
			_lettingGo = true;
			// The game's drop_object (both arms) has no move of its own: the arms simply open from their hold.
			if ( !_carried.TwoHanded ) PlayGrabHand( "drop_item_left" );
		}
	}

	/// <summary>Carry the thing at the hand: the model's grip helper sits on the bone the off hand holds things by.</summary>
	void HoldCarried()
	{
		if ( !_carried.IsValid() || !_grabHandRenderer.IsValid() ) return;
		if ( !_grabHandRenderer.TryGetBoneTransform( "item_attachment", out var item ) ) return;

		var grip = _carried.Grip;
		var rotation = item.Rotation * grip.Rotation.Inverse;
		var go = _carried.GameObject;
		var scale = go.WorldScale;

		var holdAt = item.Position;
		if ( !_carried.TwoHanded && _grabHandRenderer.TryGetBoneTransform( "hand_l", out var wrist ) && _grabHandRenderer.TryGetBoneTransform( "middlefinger_l01", out var knuckle ) )
			holdAt = Vector3.Lerp( wrist.Position, knuckle.Position, CarryPalm );
		var position = holdAt - rotation * ( grip.Position * scale );

		if ( _carried.TwoHanded ) position += EdgeToHands( position, rotation, scale );

		// Being picked up: it lies still while the hand reaches down for it, then is drawn up into the hand.
		float reached = _lettingGo ? 1f : Math.Clamp( ( _heldSince - _carryReach ) / CarryLiftTime, 0f, 1f );
		if ( reached < 1f )
		{
			float t = reached * reached * ( 3f - 2f * reached );
			position = Vector3.Lerp( _carryFrom.Position, position, t );
			rotation = Rotation.Slerp( _carryFrom.Rotation, rotation, t );
		}
		go.WorldRotation = rotation;
		go.WorldPosition = position;
	}

	/// <summary>
	/// How far to move a thing carried in both arms so that the hands are at its near edge: a big thing whose grip
	/// helper is at its middle would otherwise be held with the hands inside it, and fill the view.
	/// </summary>
	Vector3 EdgeToHands( Vector3 position, Rotation rotation, Vector3 scale )
	{
		if ( !_grabHandRenderer.TryGetBoneTransform( "hand_l", out var left ) || !_grabHandRenderer.TryGetBoneTransform( "hand_r", out var right ) ) return Vector3.Zero;

		var view = _grabHand.WorldTransform;
		var l = view.PointToLocal( left.Position );
		var r = view.PointToLocal( right.Position );
		float handsAhead = MathF.Max( l.x, r.x ), handsUp = MathF.Max( l.z, r.z );

		var corners = _carried.Shape.Corners.Select( c => view.PointToLocal( position + rotation * ( c * scale ) ) ).ToList();
		float near = corners.Min( c => c.x );
		float top = corners.Where( c => c.x < near + 10f ).Max( c => c.z );

		float push = MathF.Max( handsAhead - CarryEdgeIn - near, 0f );
		float drop = MathF.Max( top - ( handsUp + CarryTopAbove ), 0f );
		return view.Rotation * new Vector3( push, 0f, -drop );
	}

	/// <summary>Where the thing lay when it was taken, and when the hand's pick-up move has come down to it.</summary>
	global::Transform _carryFrom;
	float _carryReach;

	/// <summary>The share of the pick-up move the hand takes to reach down, and how long it then takes to draw it up.</summary>
	const float CarryReachShare = 0.3f, CarryLiftTime = 0.25f;

	/// <summary>Let go of the thing in hand: thrown, put down, or because it is gone.</summary>
	void PutDown( Vector3 velocity )
	{
		var thing = _carried;
		_carried = null;
		_lettingGo = false;

		foreach ( var solid in _carriedSolids ) if ( solid.IsValid() ) solid.Enabled = true;
		_carriedSolids.Clear();

		if ( thing.IsValid() && _carriedBody.IsValid() )
		{
			_carriedBody.MotionEnabled = true;
			_carriedBody.Velocity = velocity;
			_carriedBody.AngularVelocity = velocity.Length > 1f ? Vector3.Random * 2f : Vector3.Zero;
		}
		_carriedBody = null;

		var inventory = _player.IsValid() ? _player.GameObject.Components.Get<BaseInventoryComponent>( FindMode.EverythingInSelfAndDescendants ) : null;
		if ( inventory.IsValid() && _weaponBeforeGrab.IsValid() && inventory.Items.Contains( _weaponBeforeGrab ) && !inventory.ActiveItem.IsValid() )
			inventory.Switch( _weaponBeforeGrab, false );
		_weaponBeforeGrab = null;

		_grabHandGone = 0.5f;
	}
}
