using System;
using System.Linq;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// Where the driving meets the damage system, which is a component of its own (<see cref="VehicleDamage"/>):
/// the driving asks it how much the engine still pulls and which tyres are flat, and shows the wreck once it
/// says the vehicle is gone. It tells the damage system where the wheels are, so a hit can be put to the right part.
/// </summary>
public sealed partial class MountVehicle
{
	VehicleDamage _damage;
	bool _wreckShown;

	/// <summary>The vehicle's damage system, where it has one.</summary>
	public VehicleDamage Damage => _damage.IsValid() ? _damage : _damage = Components.Get<VehicleDamage>();

	/// <summary>Whether the vehicle has been destroyed.</summary>
	public bool Wrecked => Damage.IsValid() && Damage.Wrecked;

	float EnginePull => Damage.IsValid() ? Damage.Power : 1f;

	public int WheelCount => _wheels.Count;
	public Vector3 WheelRest( int wheel ) => _wheels[wheel].Rest;
	public float WheelRadius( int wheel ) => _wheels[wheel].Radius;

	/// <summary>Put everyone who is sitting in the vehicle out of it, and stop it being driven from code.</summary>
	public void ThrowEveryoneOut()
	{
		Remote = null;
		RemoteFire = false;
		foreach ( var seat in AllSeats() )
		{
			var sitter = seat.GetOccupant();
			if ( sitter.IsValid() ) seat.Eject( sitter );
		}
	}

	void UpdateDamage()
	{
		if ( Wrecked && !_wreckShown ) ShowWreck();
	}

	/// <summary>The whole vehicle gives way to the model of its wreck, where the installed game has one; without one it is left standing.</summary>
	void ShowWreck()
	{
		_wreckShown = true;
		StopSounds();

		var mount = GameMount.Current;
		Model wreck = null;
		if ( mount is not null && _definition?.WreckFile is not null )
			wreck = mount.LoadWithout( _definition.WreckFile, Array.Empty<string>() );
		if ( wreck is null || !wreck.IsValid() || wreck.IsError || !_shown.IsValid() ) return;

		foreach ( var child in _shown.Children.ToList() ) child.Enabled = false;
		var left = new GameObject( _shown, true, "Wreck" );
		left.AddComponent<ModelRenderer>().Model = wreck;
	}

	void RemoveDamageExtras()
	{
	}
}
