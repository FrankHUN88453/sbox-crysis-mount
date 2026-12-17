using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Effects;
using CrysisMount.Weapons;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// The seats beyond the driver's, and the guns on their turning mounts where the vehicle carries them. Whoever uses the
/// vehicle is given the free seat nearest to where they stand, and whoever uses it again from a seat gets out; whoever
/// sits at a gun, the driver of a tank too, turns it by looking and fires it.
/// </summary>
public sealed partial class MountVehicle : Component.IPressable
{
	/// <summary>Every seat, the driver's among them, in the order the vehicle's description gives them.</summary>
	[Property] public List<BaseChair> Seats { get; set; } = new();

	/// <summary>The seat at the gun, where there is one apart from the driver's.</summary>
	[Property] public BaseChair GunSeat { get; set; }

	/// <summary>A gun on its mount: the part that swings round, the part that tips, and who works it.</summary>
	sealed class Turret
	{
		public VehicleDefinition.Seat Place;
		public BaseChair Chair;
		public GameObject Turn, Tip;
		public WeaponDefinition Gun;
		public bool GunRead;
		public TimeSince SinceShot = 10f;
		public bool WasPulling;
		/// <summary>A gun fixed to the vehicle, firing along its nose.</summary>
		public bool Fixed;
		/// <summary>Fired with the second trigger: an aircraft's rockets.</summary>
		public bool Secondary;
		/// <summary>Rounds left; below zero for a gun that never runs dry.</summary>
		public int Ammo = -1, Carried = -1;
		public string Key => Place.TurnPart ?? ( Secondary ? "missiles " : "fixed " ) + Place.Name;
	}

	readonly List<Turret> _turrets = new();

	/// <summary>Eyes the game carries on a turning part: they go round with the gun they look along.</summary>
	readonly List<(GameObject Eye, GameObject On, Vector3 Offset)> _carriedEyes = new();

	void CarryEyes()
	{
		for ( int i = 0; i < _definition.Seats.Count && i < Seats.Count; i++ )
		{
			var place = _definition.Seats[i];
			var eye = Seats[i].IsValid() ? Seats[i].EyePosition : null;
			if ( place.EyeAt is not { } at || string.IsNullOrEmpty( place.EyePart ) || !eye.IsValid() ) continue;

			foreach ( var turret in _turrets )
			{
				if ( turret.Place.TipParts.Contains( place.EyePart, StringComparer.OrdinalIgnoreCase ) )
				{
					_carriedEyes.Add( (eye, turret.Tip, at - turret.Place.TipPivot) );
					break;
				}

				if ( turret.Place.TurnParts.Contains( place.EyePart, StringComparer.OrdinalIgnoreCase ) )
				{
					_carriedEyes.Add( (eye, turret.Turn, at - turret.Place.TurnPivot) );
					break;
				}
			}
		}
	}
	GameObject _shotLight;
	TimeSince _sinceLight = 10f;

	/// <summary>Whether the driver works a gun too, and so fires it rather than sounding the horn.</summary>
	bool DriverAims => _turrets.Any( x => x.Chair.IsValid() && x.Chair == Seat );

	IEnumerable<BaseChair> AllSeats()
	{
		if ( Seats is { Count: > 0 } )
		{
			foreach ( var seat in Seats ) if ( seat.IsValid() ) yield return seat;
		}
		else if ( Seat.IsValid() )
		{
			yield return Seat;
		}
	}

	BaseChair FreeSeatNear( Vector3 from )
	{
		BaseChair best = null;
		float nearest = float.MaxValue;
		foreach ( var seat in AllSeats() )
		{
			if ( seat.IsOccupied ) continue;

			// Where one gets in from says which seat is meant better than where the seat itself is.
			var door = seat.ExitPoints is { Length: > 0 } && seat.ExitPoints[0].IsValid() ? seat.ExitPoints[0].WorldPosition : seat.WorldPosition;
			float apart = ( door - from ).Length;
			if ( apart >= nearest ) continue;
			nearest = apart;
			best = seat;
		}

		return best;
	}

	/// <summary>The seat of this vehicle the player sits in, if they sit in one.</summary>
	BaseChair SeatOf( PlayerController player )
	{
		if ( !player.IsValid() ) return null;
		return AllSeats().FirstOrDefault( x => x.IsOccupied && x.GetOccupant() == player );
	}

	static PlayerController PlayerOf( Component source ) =>
		source.IsValid() ? source.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors ) : null;

	bool IPressable.CanPress( IPressable.Event e )
	{
		// Someone already inside is let out, whatever state the vehicle is in.
		if ( SeatOf( PlayerOf( e.Source ) ) is { } sitting ) return sitting.CanLeave( PlayerOf( e.Source ) );
		return !Wrecked && AllSeats().Any( x => !x.IsOccupied );
	}

	bool IPressable.Press( IPressable.Event e )
	{
		var player = PlayerOf( e.Source );
		if ( !player.IsValid() ) return false;

		if ( SeatOf( player ) is { } sitting )
		{
			sitting.AskToLeave( player );
			return true;
		}

		if ( Wrecked ) return false;

		var seat = FreeSeatNear( player.WorldPosition );
		if ( !seat.IsValid() ) return false;

		seat.Sit( player );
		return true;
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var player = PlayerOf( e.Source );
		if ( SeatOf( player ) is not null ) return new IPressable.Tooltip( "Get out", "logout", "" );

		var seat = player.IsValid() ? FreeSeatNear( player.WorldPosition ) : null;
		if ( !seat.IsValid() ) return null;
		bool gun = _turrets.Any( x => x.Chair == seat );
		return new IPressable.Tooltip( seat == Seat ? "Drive" : gun ? "Man the gun" : "Get in", seat == Seat ? "directions_car" : "airline_seat_recline_normal", "" );
	}

	/// <summary>
	/// Each gun's mount and the gun, each hung where it turns, the gun on the mount, with all that hangs on either.
	/// A gun that stands on another's mount, as the machine gun on a tank's turret, is carried round with it.
	/// </summary>
	void BuildTurrets( GameMount mount )
	{
		var places = new List<(VehicleDefinition.Seat Place, BaseChair Chair)>();
		for ( int i = 0; i < _definition.Seats.Count; i++ )
		{
			var place = _definition.Seats[i];
			if ( !place.Gunner ) continue;

			// Two seats can work one gun; the first one given keeps it.
			if ( places.Any( x => x.Place.TurnPart.Equals( place.TurnPart, StringComparison.OrdinalIgnoreCase ) ) ) continue;
			places.Add( (place, Seats is { Count: > 0 } && i < Seats.Count ? Seats[i] : place.Driver ? Seat : GunSeat) );
		}

		bool Carries( VehicleDefinition.Seat outer, VehicleDefinition.Seat inner ) =>
			outer != inner && outer.TurnParts.Concat( outer.TipParts ).Contains( inner.TurnPart, StringComparer.OrdinalIgnoreCase );

		// Outer mounts first, so that a mount standing on one has it to stand on.
		foreach ( var (place, chair) in places.OrderBy( x => places.Count( y => Carries( y.Place, x.Place ) ) ) )
		{
			var turret = new Turret { Place = place, Chair = chair };

			// What stands on another gun's mount belongs to that gun, not to this one.
			var theirs = new HashSet<string>( places.Where( x => Carries( place, x.Place ) ).SelectMany( x => x.Place.TurnParts.Concat( x.Place.TipParts ) ), StringComparer.OrdinalIgnoreCase );

			var host = _turrets.LastOrDefault( x => Carries( x.Place, place ) );
			GameObject on = _shown;
			Vector3 from = Vector3.Zero;
			if ( host is not null )
			{
				bool onGun = host.Place.TipParts.Contains( place.TurnPart, StringComparer.OrdinalIgnoreCase );
				on = onGun ? host.Tip : host.Turn;
				from = onGun ? host.Place.TipPivot : host.Place.TurnPivot;
			}

			turret.Turn = new GameObject( on, true, "Gun mount " + place.TurnPart );
			turret.Turn.LocalPosition = place.TurnPivot - from;
			BBox? swings = null;
			foreach ( var part in place.TurnParts.Where( x => !theirs.Contains( x ) ) ) swings = Grow( swings, Hang( mount, turret.Turn, part, place.TurnPivot ) );
			Solid( turret.Turn, swings );

			turret.Tip = new GameObject( turret.Turn, true, "Gun " + place.TipPart );
			turret.Tip.LocalPosition = place.TipPivot - place.TurnPivot;
			BBox? tips = null;
			foreach ( var part in place.TipParts.Where( x => !theirs.Contains( x ) ) ) tips = Grow( tips, Hang( mount, turret.Tip, part, place.TipPivot ) );
			Solid( turret.Tip, tips );

			// The gun the game sets on the part, where it is a model of its own rather than part of the vehicle's.
			if ( !string.IsNullOrEmpty( place.GunModel ) )
			{
				var model = Model.Load( mount.AssetPath( GameMount.ModelPath( place.GunModel ) ) );
				if ( model is not null && model.IsValid() && !model.IsError )
				{
					var drawn = new GameObject( turret.Tip, true, "Gun model" );
					drawn.LocalPosition = place.GunAt - place.TipPivot;
					drawn.LocalRotation = place.GunTurn;
					drawn.AddComponent<ModelRenderer>().Model = model;
				}
			}

			_turrets.Add( turret );
		}

		// Guns fixed to the vehicle fire from its nose, where the one at the controls points it.
		for ( int i = 0; i < _definition.Seats.Count; i++ )
		{
			var place = _definition.Seats[i];
			if ( place.FixedGunFile is null ) continue;

			var nose = new GameObject( _shown, true, "Fixed gun " + place.Name );
			nose.LocalPosition = new Vector3( _bodyBox.Maxs.x - 30f, 0f, _bodyBox.Mins.z + _bodyBox.Size.z * 0.3f );
			var chair = Seats is { Count: > 0 } && i < Seats.Count ? Seats[i] : Seat;
			_turrets.Add( new Turret { Place = place, Chair = chair, Turn = nose, Tip = nose, Fixed = true } );
			if ( place.MissileFile is not null )
				_turrets.Add( new Turret { Place = place, Chair = chair, Turn = nose, Tip = nose, Fixed = true, Secondary = true } );
		}

		CarryEyes();
	}

	/// <summary>Hang a part of the model on a turning piece; the room it takes up there, if it was shown.</summary>
	BBox? Hang( GameMount mount, GameObject on, string part, Vector3 pivot )
	{
		var model = mount.LoadPart( _definition.ModelFile, part, _definition.Material );
		if ( model is null || !model.IsValid() || model.IsError ) return null;

		var drawn = new GameObject( on, true, part );
		drawn.LocalPosition = -pivot;
		drawn.AddComponent<ModelRenderer>().Model = model;
		return model.Bounds.Translate( -pivot );
	}

	static BBox? Grow( BBox? box, BBox? more ) => more is not { } add ? box : box is { } had ? had.AddBBox( add ) : add;

	/// <summary>A turning piece is as solid as the vehicle: one cannot walk through a turret or its barrel.</summary>
	static void Solid( GameObject piece, BBox? room )
	{
		if ( room is not { } box || box.Size.x < 2f || box.Size.y < 2f || box.Size.z < 2f ) return;
		var solid = piece.AddComponent<BoxCollider>();
		solid.Center = box.Center;
		solid.Scale = box.Size;
	}

	WeaponDefinition GunOf( Turret turret )
	{
		if ( turret.GunRead ) return turret.Gun;
		turret.GunRead = true;

		string file = turret.Secondary ? turret.Place.MissileFile : turret.Place.GunFile ?? turret.Place.FixedGunFile;
		if ( file is null ) return null;

		try
		{
			turret.Gun = WeaponDefinition.Read( GameMount.Current, file, true );

			// What it carries, as the vehicle's file counts it; a gun of endless rounds is not counted.
			if ( turret.Gun?.AmmoType is { } kind && _definition?.AmmoCapacity.TryGetValue( kind, out int carried ) == true && carried > 0 )
				turret.Ammo = turret.Carried = carried;
		}
		catch ( Exception )
		{
			turret.Gun = null;
		}

		return turret.Gun;
	}

	/// <summary>Where the first gun points now, in the world.</summary>
	public Rotation GunAim => _turrets.FirstOrDefault()?.Tip is { } tip && tip.IsValid() ? tip.WorldRotation : WorldRotation;

	/// <summary>Have the guns fire from code, as their gunners would by holding the trigger. For checking.</summary>
	public bool RemoteFire { get; set; }

	/// <summary>How many rounds the guns have fired.</summary>
	public int ShotsFired { get; private set; }

	void UpdateTurret()
	{
		if ( _shotLight.IsValid() && _sinceLight > 0.05f ) _shotLight.Enabled = false;
		foreach ( var turret in _turrets ) UpdateTurret( turret );

		// Only where the eye is follows the gun; which way one looks stays one's own.
		foreach ( var (eye, on, offset) in _carriedEyes )
			if ( eye.IsValid() && on.IsValid() ) eye.WorldPosition = on.WorldTransform.PointToWorld( offset );
	}

	void UpdateTurret( Turret turret )
	{
		if ( !turret.Turn.IsValid() || !turret.Tip.IsValid() ) return;

		var gunner = turret.Chair.IsValid() ? turret.Chair.GetOccupant() : null;
		if ( gunner.IsValid() && !turret.Fixed )
		{
			// The mount swings and the gun tips to where the gunner looks, as fast and as far as each can go.
			var want = ( turret.Turn.Parent.WorldRotation.Inverse * gunner.EyeAngles.ToRotation() ).Angles();
			float step = Math.Clamp( Time.Delta * ( turret.Chair == Seat ? 5f : 14f ), 0f, 1f );
			turret.Turn.LocalRotation = Rotation.Slerp( turret.Turn.LocalRotation, Rotation.FromYaw( want.yaw ), step );
			turret.Tip.LocalRotation = Rotation.Slerp( turret.Tip.LocalRotation, Rotation.FromPitch( Math.Clamp( want.pitch, -55f, 25f ) ), step );
		}

		if ( Wrecked ) return;

		bool pulling = ( RemoteFire && !turret.Secondary ) || ( gunner.IsValid() && !gunner.IsProxy && Input.Down( turret.Secondary ? "attack2" : "attack1" ) );
		bool fresh = pulling && !turret.WasPulling;
		turret.WasPulling = pulling;
		if ( !pulling ) return;

		var gun = GunOf( turret );
		bool shells = gun is not null && gun.ProjectileSpeed > 0f;

		// A gun that is not automatic fires once for each pull of the trigger.
		if ( gun is not null && !gun.Automatic && !fresh && !RemoteFire ) return;

		float gap = 60f / Math.Clamp( gun?.RoundsPerMinute ?? 600f, 10f, 1200f );
		if ( turret.SinceShot < gap ) return;
		if ( turret.Ammo == 0 ) return;
		turret.SinceShot = 0f;
		if ( turret.Ammo > 0 ) turret.Ammo--;
		if ( !turret.Secondary ) PlayFireMotion( turret.Place );

		var aim = turret.Tip.WorldRotation;
		float wide = shells ? 0.1f : Math.Clamp( gun?.Spread ?? 1f, 0.3f, 3f ) * 0.5f;
		var way = ( aim * Rotation.From( Random.Shared.Float( -wide, wide ), Random.Shared.Float( -wide, wide ), 0f ) ).Forward;
		var from = Muzzle( turret );
		var shooter = gunner.IsValid() ? gunner.GameObject : GameObject;

		ShotsFired++;

		if ( shells )
		{
			Shell( gun.Name, from, way, shooter );
			ShotEffects( turret.Key, from, from + way * 400f, -way, false );
			if ( _body.IsValid() ) _body.ApplyImpulseAt( from, -way * _body.Mass * 30f );
			return;
		}

		var hit = Scene.Trace.Ray( from, from + way * 12000f )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "trigger", "viewmodel", "effect" )
			.UseHitboxes()
			.Run();

		if ( hit.Hit && hit.GameObject.IsValid() && ( !gunner.IsValid() || !hit.GameObject.IsDescendant( gunner.GameObject ) && hit.GameObject != gunner.GameObject ) )
		{
			float harm = Math.Clamp( gun?.Damage ?? 30f, 5f, 200f );
			var struck = hit.GameObject.Components.Get<IDamageable>( FindMode.EverythingInSelfAndAncestors );
			struck?.OnDamage( new DamageInfo( harm, shooter, GameObject ) { Position = hit.HitPosition, Origin = from } );
			if ( hit.Body.IsValid() ) hit.Body.ApplyImpulseAt( hit.HitPosition, way * harm * 60f );
		}

		ShotEffects( turret.Key, from, hit.Hit ? hit.HitPosition : from + way * 12000f, hit.Hit ? hit.Normal : -way, hit.Hit );
	}

	/// <summary>The end of the barrel: the far end of the part that tips, along the way it points.</summary>
	static Vector3 Muzzle( Turret turret )
	{
		float reach = 45f;
		foreach ( var shown in turret.Tip.Components.GetAll<ModelRenderer>( FindMode.EverythingInDescendants ) )
		{
			if ( shown.Model is null ) continue;
			var box = shown.Model.Bounds;
			foreach ( var corner in box.Corners )
			{
				var at = turret.Tip.WorldTransform.PointToLocal( shown.WorldTransform.PointToWorld( corner ) );
				reach = MathF.Max( reach, at.x );
			}
		}

		return turret.Tip.WorldPosition + turret.Tip.WorldRotation.Forward * ( reach + 8f );
	}

	/// <summary>A shell, flying as the game's ammunition says and going off where it lands.</summary>
	[Rpc.Host]
	void Shell( string named, Vector3 from, Vector3 way, GameObject shooter )
	{
		var gun = _turrets.Select( GunOf ).FirstOrDefault( x => x?.Name == named && x.ProjectileSpeed > 0f );
		if ( gun is null ) return;

		var go = new GameObject( true, "Shell" );
		go.WorldPosition = from;
		go.WorldRotation = Rotation.LookAt( way );
		go.Tags.Add( "effect" );

		if ( !string.IsNullOrEmpty( gun.ProjectileModel ) )
		{
			var model = Model.Load( GameMount.Current.AssetPath( GameMount.ModelPath( gun.ProjectileModel ) ) );
			if ( model.IsValid() && !model.IsError ) go.AddComponent<ModelRenderer>().Model = model;
		}

		var shell = go.AddComponent<MountedRocket>();
		shell.Velocity = way.Normal * gun.ProjectileSpeed * GameMount.Scale;
		shell.Gravity = gun.ProjectileGravity * GameMount.Scale;
		shell.Thrust = gun.ProjectileThrust * GameMount.Scale;
		shell.Life = gun.ProjectileLife;
		shell.BlastRadius = gun.BlastRadius * GameMount.Scale;
		shell.Damage = gun.Damage;
		shell.TrailEffect = gun.TrailEffect;
		shell.BlastEffect = gun.BlastEffect;
		shell.BlastSound = gun.BlastSound;
		shell.Instigator = shooter.IsValid() ? shooter : GameObject;
		go.NetworkSpawn();
	}

	/// <summary>What everyone sees and hears of a shot: the report, the flash at the gun and the puff where it lands.</summary>
	[Rpc.Broadcast]
	void ShotEffects( string mountPart, Vector3 from, Vector3 to, Vector3 normal, bool landed )
	{
		if ( Application.IsDedicatedServer ) return;

		var turret = _turrets.FirstOrDefault( x => x.Key == mountPart ) ?? _turrets.FirstOrDefault();
		var gun = turret is null ? null : GunOf( turret );
		if ( gun?.FireSounds is { Count: > 0 } reports )
		{
			var file = SoundFile.Load( reports[Random.Shared.Next( reports.Count )] );
			if ( file is not null && file.IsValid() )
			{
				var handle = Sound.PlayFile( file, 1f, Random.Shared.Float( 0.97f, 1.03f ) );
				if ( handle.IsValid() ) handle.Position = from;
			}
		}

		if ( !string.IsNullOrEmpty( gun?.MuzzleEffect ) && turret?.Tip is { } tip && tip.IsValid() )
			EffectPlayer.Play( gun.MuzzleEffect, from, tip.WorldRotation, null, false, 1.5f );

		if ( !_shotLight.IsValid() )
		{
			_shotLight = new GameObject( true, "Shot light" );
			_shotLight.NetworkMode = NetworkMode.Never;
			_shotLight.Flags |= GameObjectFlags.NotSaved;
			var light = _shotLight.AddComponent<PointLight>();
			light.LightColor = new Color( 1f, 0.85f, 0.6f ) * 3f;
			light.Radius = 220f;
			light.Shadows = false;
		}

		_shotLight.WorldPosition = from;
		_shotLight.Enabled = true;
		_sinceLight = 0f;

		if ( landed ) EffectPlayer.Play( "bullet.hit_default.a", to + normal, Rotation.LookAt( normal ), null, false, 3f );
	}

	void RemoveTurretExtras()
	{
		if ( _shotLight.IsValid() ) _shotLight.Destroy();
	}
}
