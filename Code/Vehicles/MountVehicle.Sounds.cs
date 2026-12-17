using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Vehicles;

/// <summary>
/// What the vehicle sounds like: the installed game's own recordings of it starting, idling, running and stopping,
/// mixed here by how hard the engine works.
/// </summary>
public sealed partial class MountVehicle
{
	const string SoundFolder = "sounds/vehicles/";

	string _idleSound, _runSound, _startSound, _stopSound, _hornSound;
	SoundHandle _idle, _run;
	bool _soundsFound, _wasRunning;
	TimeSince _sinceHorn = 10f;

	/// <summary>How loud vehicles are, from 0 to 1.</summary>
	public static float Loudness { get; set; } = 0.8f;

	/// <summary>
	/// The recordings that go with this vehicle, picked by name from those the installed game keeps for its vehicles:
	/// first from the set named as the vehicle is, then from any set its name ends with, then from another
	/// wheeled vehicle's for whatever is still wanting.
	/// </summary>
	void FindSounds()
	{
		if ( _soundsFound ) return;
		_soundsFound = true;

		var mount = GameMount.Current;
		if ( mount is null || _definition is null ) return;

		string prefix = mount.AssetPath( SoundFolder );
		var all = mount.GetAll( ResourceType.Sound ).Select( x => x.Path )
			.Where( x => x.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) ).ToList();
		if ( all.Count == 0 ) return;

		string stem = System.IO.Path.GetFileNameWithoutExtension( _definition.File ).ToLowerInvariant();
		string Set( string path )
		{
			string folder = path[prefix.Length..];
			int slash = folder.IndexOf( '/' );
			if ( slash > 0 ) folder = folder[..slash];
			return folder.StartsWith( "vehicles_" ) ? folder["vehicles_".Length..] : folder;
		}

		var sets = all.GroupBy( Set ).ToDictionary( x => x.Key, x => x.ToList(), StringComparer.OrdinalIgnoreCase );
		var order = new List<List<string>>();
		if ( sets.TryGetValue( stem, out var own ) ) order.Add( own );
		foreach ( var (name, paths) in sets.OrderByDescending( x => x.Key.Length ) )
			if ( name.Length >= 3 && stem != name && stem.EndsWith( name ) ) order.Add( paths );
		foreach ( var fallback in new[] { "ltv", "asian_truck" } )
			if ( sets.TryGetValue( fallback, out var other ) && !order.Contains( other ) ) order.Add( other );

		string Pick( params string[] words )
		{
			foreach ( var paths in order )
			{
				foreach ( var word in words )
				{
					var hit = paths.Where( x => System.IO.Path.GetFileNameWithoutExtension( x ).Contains( word, StringComparison.OrdinalIgnoreCase )
						&& !x.Contains( "damage", StringComparison.OrdinalIgnoreCase ) ).OrderBy( x => x.Length ).FirstOrDefault();
					if ( hit is not null ) return hit;
				}
			}

			return null;
		}

		_idleSound = Pick( "engine_idle", "run_idle", "idle" );
		_runSound = Pick( "engine_loop", "run_close", "rolling_loop" );
		_startSound = Pick( "_start" );
		_stopSound = Pick( "_stop" );
		_hornSound = Pick( "horn" );
	}

	/// <summary>Which recordings this vehicle uses and which of the two engine sounds are playing now, for checking.</summary>
	public string SoundsUsed
	{
		get
		{
			FindSounds();
			string Leaf( string path ) => path is null ? "none" : System.IO.Path.GetFileNameWithoutExtension( path );
			return $"idle {Leaf( _idleSound )} (playing {_idle.IsValid() && !_idle.IsStopped}), run {Leaf( _runSound )} (playing {_run.IsValid() && !_run.IsStopped}), start {Leaf( _startSound )}, stop {Leaf( _stopSound )}, horn {Leaf( _hornSound )}";
		}
	}

	SoundHandle PlayAt( string path, float volume, float pitch = 1f )
	{
		if ( path is null ) return null;

		var file = SoundFile.Load( path );
		if ( file is null || !file.IsValid() ) return null;

		var handle = Sound.PlayFile( file, volume, pitch );
		if ( !handle.IsValid() ) return null;

		handle.Position = WorldPosition;
		handle.Parent = GameObject;
		handle.FollowParent = true;
		return handle;
	}

	/// <summary>Sound the horn, if the vehicle has one.</summary>
	public void Horn()
	{
		FindSounds();
		if ( _sinceHorn < 0.6f ) return;
		_sinceHorn = 0f;
		PlayAt( _hornSound, Loudness );
	}

	void UpdateSounds()
	{
		if ( Loudness <= 0f )
		{
			StopSounds();
			return;
		}

		FindSounds();

		if ( Running != _wasRunning )
		{
			_wasRunning = Running;
			PlayAt( Running ? _startSound : _stopSound, Loudness * 0.9f );
			if ( !Running ) StopLoops( 0.4f );
		}

		if ( !Running ) return;

		// A recording that was not made to go round is begun again when it ends.
		if ( !_idle.IsValid() || _idle.IsStopped ) _idle = PlayAt( _idleSound, 0f );
		if ( !_run.IsValid() || _run.IsStopped ) _run = PlayAt( _runSound, 0f );

		// Idling gives way to the running engine as it works harder, and the running engine rises in pitch.
		float work = Math.Clamp( Revs * 1.4f, 0f, 1f );
		if ( _idle.IsValid() )
		{
			_idle.Volume = Loudness * ( _run.IsValid() ? 1f - work * 0.85f : 1f );
			_idle.Pitch = 0.95f + Revs * ( _run.IsValid() ? 0.25f : 0.9f );
		}

		if ( _run.IsValid() )
		{
			_run.Volume = Loudness * work;
			_run.Pitch = 0.75f + Revs * 0.6f;
		}
	}

	void StopLoops( float fade )
	{
		if ( _idle.IsValid() ) _idle.Stop( fade );
		if ( _run.IsValid() ) _run.Stop( fade );
		_idle = _run = null;
	}

	void StopSounds()
	{
		StopLoops( 0.15f );
		_wasRunning = false;
	}
}
