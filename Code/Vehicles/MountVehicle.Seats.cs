using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Effects;
using CrysisMount.Weapons;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// The seats beyond the driver's, and the gun on its turning mount where the vehicle carries one. Whoever uses the
/// vehicle is given the free seat nearest to where they stand; whoever sits at the gun turns it by looking and fires it.
/// </summary>
public sealed partial class MountVehicle : Component.IPressable
{
	/// <summary>Every seat, the driver's among them.</summary>
	[Property] public List<BaseChair> Seats { get; set; } = new();

	/// <summary>The seat at the gun, where there is one.</summary>
	[Property] public BaseChair GunSeat { get; set; }

	GameObject _turn, _tip;
	WeaponDefinition _gun;
	bool _gunRead;
	TimeSince _sinceShot = 10f;
	GameObject _shotLight;
	TimeSince _sinceLight = 10f;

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

	static PlayerController PlayerOf( Component source ) =>
		source.IsValid() ? source.Components.Get<PlayerController>( FindMode.EverythingInSelfAndAncestors ) : null;

	bool IPressable.CanPress( IPressable.Event e ) => !Wrecked && AllSeats().Any( x => !x.IsOccupied );

	bool IPressable.Press( IPressable.Event e )
	{
		var player = PlayerOf( e.Source );
		if ( !player.IsValid() || Wrecked ) return false;

		var seat = FreeSeatNear( player.WorldPosition );
		if ( !seat.IsValid() ) return false;

		seat.Sit( player );
		return true;
	}

	IPressable.Tooltip? IPressable.GetTooltip( IPressable.Event e )
	{
		var player = PlayerOf( e.Source );
		var seat = player.IsValid() ? FreeSeatNear( player.WorldPosition ) : null;
		if ( !seat.IsValid() ) return null;
		return new IPressable.Tooltip( seat == Seat ? "Drive" : seat == GunSeat ? "Man the gun" : "Get in", seat == Seat ? "directions_car" : "airline_seat_recline_normal", "" );
	}

	/// <summary>The gun's mount and the gun, each hung where it turns, the gun on the mount.</summary>
	void BuildTurret( GameMount mount )
	{
		var seat = _definition.Seats.FirstOrDefault( x => x.Gunner );
		if ( seat is null ) return;

		var mountModel = mount.LoadPart( _definition.ModelFile, seat.TurnPart, _definition.Material );
		var gunModel = mount.LoadPart( _definition.ModelFile, seat.TipPart, _definition.Material );

		_turn = new GameObject( _shown, true, "Gun mount" );
		_turn.LocalPosition = seat.TurnPivot;
		if ( mountModel is not null && mountModel.IsValid() && !mountModel.IsError )
		{
			var drawn = new GameObject( _turn, true, "Mount" );
			drawn.LocalPosition = -seat.TurnPivot;
			drawn.AddComponent<ModelRenderer>().Model = mountModel;
		}

		_tip = new GameObject( _turn, true, "Gun" );
		_tip.LocalPosition = seat.TipPivot - seat.TurnPivot;
		if ( gunModel is not null && gunModel.IsValid() && !gunModel.IsError )
		{
			var drawn = new GameObject( _tip, true, "Gun" );
			drawn.LocalPosition = -seat.TipPivot;
			drawn.AddComponent<ModelRenderer>().Model = gunModel;
		}
	}

	WeaponDefinition Gun()
	{
		if ( _gunRead ) return _gun;
		_gunRead = true;

		string file = _definition?.Seats.FirstOrDefault( x => x.Gunner )?.GunFile;
		if ( file is null ) return null;

		try
		{
			_gun = WeaponDefinition.Read( GameMount.Current, file );
		}
		catch ( Exception )
		{
			_gun = null;
		}

		return _gun;
	}

	/// <summary>Where the gun points now, in the world.</summary>
	public Rotation GunAim => _tip.IsValid() ? _tip.WorldRotation : WorldRotation;

	/// <summary>Have the gun fire from code, as its gunner would by holding the trigger. For checking.</summary>
	public bool RemoteFire { get; set; }

	/// <summary>How many rounds the gun has fired.</summary>
	public int ShotsFired { get; private set; }

	void UpdateTurret()
	{
		if ( !_turn.IsValid() || !_tip.IsValid() ) return;

		if ( _shotLight.IsValid() && _sinceLight > 0.05f ) _shotLight.Enabled = false;

		var gunner = GunSeat.IsValid() ? GunSeat.GetOccupant() : null;
		if ( gunner.IsValid() )
		{
			// The mount swings and the gun tips to where the gunner looks, as far as each can go.
			var want = ( WorldRotation.Inverse * gunner.EyeAngles.ToRotation() ).Angles();
			float step = Math.Clamp( Time.Delta * 14f, 0f, 1f );
			_turn.LocalRotation = Rotation.Slerp( _turn.LocalRotation, Rotation.FromYaw( want.yaw ), step );
			_tip.LocalRotation = Rotation.Slerp( _tip.LocalRotation, Rotation.FromPitch( Math.Clamp( want.pitch, -55f, 25f ) ), step );
		}

		if ( Wrecked ) return;

		bool pulling = RemoteFire || ( gunner.IsValid() && !gunner.IsProxy && Input.Down( "attack1" ) );
		if ( !pulling ) return;

		var gun = Gun();
		float gap = 60f / Math.Clamp( gun?.RoundsPerMinute ?? 600f, 120f, 1200f );
		if ( _sinceShot < gap ) return;
		_sinceShot = 0f;

		var aim = _tip.WorldRotation;
		float wide = Math.Clamp( gun?.Spread ?? 1f, 0.3f, 3f ) * 0.5f;
		var way = ( aim * Rotation.From( Random.Shared.Float( -wide, wide ), Random.Shared.Float( -wide, wide ), 0f ) ).Forward;
		var from = _tip.WorldPosition + aim.Forward * 45f;

		var hit = Scene.Trace.Ray( from, from + way * 12000f )
			.IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "trigger", "viewmodel", "effect" )
			.UseHitboxes()
			.Run();

		if ( hit.Hit && hit.GameObject.IsValid() && ( !gunner.IsValid() || !hit.GameObject.IsDescendant( gunner.GameObject ) && hit.GameObject != gunner.GameObject ) )
		{
			float harm = Math.Clamp( gun?.Damage ?? 30f, 5f, 200f );
			var struck = hit.GameObject.Components.Get<IDamageable>( FindMode.EverythingInSelfAndAncestors );
			struck?.OnDamage( new DamageInfo( harm, gunner.IsValid() ? gunner.GameObject : GameObject, GameObject ) { Position = hit.HitPosition, Origin = from } );
			if ( hit.Body.IsValid() ) hit.Body.ApplyImpulseAt( hit.HitPosition, way * harm * 60f );
		}

		ShotsFired++;
		ShotEffects( from, hit.Hit ? hit.HitPosition : from + way * 12000f, hit.Hit ? hit.Normal : -way, hit.Hit );
	}

	/// <summary>What everyone sees and hears of a shot: the report, the flash at the gun and the puff where it lands.</summary>
	[Rpc.Broadcast]
	void ShotEffects( Vector3 from, Vector3 to, Vector3 normal, bool landed )
	{
		if ( Application.IsDedicatedServer ) return;

		var gun = Gun();
		if ( gun?.FireSounds is { Count: > 0 } reports )
		{
			var file = SoundFile.Load( reports[Random.Shared.Next( reports.Count )] );
			if ( file is not null && file.IsValid() )
			{
				var handle = Sound.PlayFile( file, 1f, Random.Shared.Float( 0.97f, 1.03f ) );
				if ( handle.IsValid() ) handle.Position = from;
			}
		}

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
