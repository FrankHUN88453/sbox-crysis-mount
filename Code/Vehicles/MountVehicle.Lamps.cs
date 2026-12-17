using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Effects;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// The vehicle's lamps and exhaust as its description has them: head, rear and search lights that the seat the game
/// gives them to switches with the flashlight key (brake lights with the brakes), each riding on its part, so a
/// helicopter's search light turns with its gun; and the engine's smoke at its exhausts while it runs.
/// </summary>
public sealed partial class MountVehicle
{
	sealed class ShownLamp
	{
		public VehicleDefinition.Lamp Lamp;
		public Light Light;
	}

	readonly List<ShownLamp> _lamps = new();
	readonly List<GameObject> _exhaustSmoke = new();
	bool _exhaustRunning;

	/// <summary>Which of the seats' lamp groups are switched on, one bit each in the order the description lists them.</summary>
	[Sync] public int LampsOn { get; set; }

	/// <summary>The object a part of the vehicle is drawn on, or the vehicle's own when it is drawn with the body.</summary>
	GameObject CarrierOf( string part )
	{
		if ( !_shown.IsValid() ) return GameObject;
		var drawn = _shown.GetAllObjects( false ).Where( x => x.Components.Get<ModelRenderer>() is not null ).ToList();
		int depth = 0;
		for ( string at = part; at is not null && depth < 64; at = _definition.Joints.GetValueOrDefault( at )?.Parent, depth++ )
		{
			var found = drawn.FirstOrDefault( x => x.Name.Equals( at, StringComparison.OrdinalIgnoreCase ) );
			if ( found is not null ) return found;
		}
		return _shown;
	}

	void BuildLamps()
	{
		if ( Application.IsDedicatedServer ) return;

		foreach ( var lamp in _definition.Lamps )
		{
			var holder = new GameObject( CarrierOf( lamp.Part ), true, "Lamp " + lamp.Name );
			holder.NetworkMode = NetworkMode.Never;
			holder.Flags |= GameObjectFlags.NotSaved;
			holder.LocalPosition = lamp.At;
			holder.LocalRotation = Rotation.LookAt( lamp.Toward );

			Light light;
			if ( lamp.Beam )
			{
				var spot = holder.AddComponent<SpotLight>();
				float half = Math.Clamp( lamp.Cone > 0f ? lamp.Cone * 0.5f : 30f, 5f, 80f );
				spot.ConeOuter = half;
				spot.ConeInner = half * 0.6f;
				spot.Radius = Math.Clamp( lamp.Reach, 100f, 3000f );
				light = spot;
			}
			else
			{
				// A glow seen on the lamp itself: a little light just around it.
				var glow = holder.AddComponent<PointLight>();
				glow.Radius = Math.Clamp( lamp.Reach * 6f, 12f, 60f );
				light = glow;
			}

			// The game's brightness, brought down to this engine's light units.
			light.LightColor = lamp.Color * Math.Clamp( lamp.Brightness * ( lamp.Beam ? 0.4f : 0.3f ), 0.3f, 8f );
			light.Shadows = lamp.Beam && lamp.Reach > 1000f;
			light.Enabled = false;
			_lamps.Add( new ShownLamp { Lamp = lamp, Light = light } );
		}
	}

	void UpdateLamps()
	{
		if ( _definition is null ) return;

		// The seat a group belongs to switches it with the flashlight key.
		if ( Input.Pressed( "flashlight" ) )
		{
			for ( int i = 0; i < _definition.LampGroups.Count && i < 31; i++ )
			{
				var group = _definition.LampGroups[i];
				if ( !group.Activation.Equals( "toggle", StringComparison.OrdinalIgnoreCase ) ) continue;
				var chair = AllSeats().FirstOrDefault( x => x.GameObject.Name.Equals( "Seat " + group.Seat, StringComparison.OrdinalIgnoreCase ) );
				var sitter = chair.IsValid() ? chair.GetOccupant() : null;
				if ( sitter.IsValid() && !sitter.IsProxy ) SwitchLamps( i );
			}
		}

		if ( _lamps.Count > 0 )
		{
			var on = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			bool braking = Running && MathF.Abs( Speed ) > 20f && _gas * Speed < 0f;
			for ( int i = 0; i < _definition.LampGroups.Count && i < 31; i++ )
			{
				var group = _definition.LampGroups[i];
				bool lit = group.Activation.Equals( "brake", StringComparison.OrdinalIgnoreCase ) ? braking : ( LampsOn & ( 1 << i ) ) != 0;
				if ( lit && !Wrecked ) on.UnionWith( group.Lamps );
			}
			foreach ( var shown in _lamps )
				if ( shown.Light.IsValid() ) shown.Light.Enabled = on.Contains( shown.Lamp.Name );
		}

		UpdateExhaust();
	}

	[Rpc.Owner]
	void SwitchLamps( int group )
	{
		LampsOn ^= 1 << group;
	}

	/// <summary>The engine's smoke: a puff as it starts, smoke while it runs and a last puff as it stops.</summary>
	void UpdateExhaust()
	{
		if ( _definition.Exhausts.Count == 0 || Application.IsDedicatedServer ) return;
		bool running = Running && !Wrecked;
		if ( running == _exhaustRunning ) return;
		_exhaustRunning = running;

		foreach ( var smoke in _exhaustSmoke )
			if ( smoke.IsValid() ) smoke.Destroy();
		_exhaustSmoke.Clear();

		foreach ( var exhaust in _definition.Exhausts )
		{
			var carrier = CarrierOf( exhaust.Part );
			var at = carrier.WorldTransform.PointToWorld( exhaust.At );
			var way = carrier.WorldRotation * Rotation.LookAt( exhaust.Toward );
			string puff = running ? _definition.ExhaustStart : _definition.ExhaustStop;
			if ( puff is not null ) EffectPlayer.Play( puff, at, way, carrier, false, 4f );
			if ( running && _definition.ExhaustRunning is { } smoke )
			{
				// Kept going for as long as the engine runs, and put out when it stops.
				var going = EffectPlayer.Play( smoke, at, way, carrier, false, 3600f, 1f, 3600f );
				if ( going.IsValid() ) _exhaustSmoke.Add( going );
			}
		}
	}

	void RemoveLamps()
	{
		foreach ( var smoke in _exhaustSmoke )
			if ( smoke.IsValid() ) smoke.Destroy();
		_exhaustSmoke.Clear();
		_lamps.Clear();
	}
}
