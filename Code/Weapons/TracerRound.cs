using System;
using CrysisMount.Effects;
using Sandbox;

namespace CrysisMount.Weapons;

/// <summary>
/// The glowing round a gun's script sends out with its shots: the game's tracer effect carried from the muzzle to where
/// the shot lands, at the speed the script gives, and gone there. Only for show, on each machine by itself.
/// </summary>
[Hide]
public sealed class TracerRound : Component
{
	Vector3 _from, _to;
	float _speed, _travelled, _length;

	public static void Fire( string effect, Vector3 from, Vector3 to, float speed )
	{
		if ( string.IsNullOrEmpty( effect ) || speed <= 0f ) return;
		var length = ( to - from ).Length;
		if ( length < 50f ) return;

		var go = new GameObject( true, "Tracer" );
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.Tags.Add( "effect" );
		go.WorldPosition = from;
		go.WorldRotation = Rotation.LookAt( to - from );

		var round = go.AddComponent<TracerRound>();
		round._from = from;
		round._to = to;
		round._speed = speed;
		round._length = length;

		float flight = length / speed;
		EffectPlayer.Play( effect, from, go.WorldRotation, go, false, flight + 0.2f );
	}

	protected override void OnUpdate()
	{
		_travelled += _speed * Time.Delta;
		if ( _travelled >= _length )
		{
			GameObject.Destroy();
			return;
		}

		WorldPosition = Vector3.Lerp( _from, _to, _travelled / _length );
	}
}
