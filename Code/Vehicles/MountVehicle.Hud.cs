using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Formats;
using CrysisMount.Hud;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// What the vehicle's own readout shows that the game works from its code rather than from the movie: the damage
/// lamps and the picture of the vehicle, the compass tape, the artificial horizon, the dials and the aiming ring.
/// The movie gives every piece and where it rests; here they are only moved, turned and stepped through their frames.
/// </summary>
public sealed partial class MountVehicle
{
	readonly Dictionary<MovieClip.Item, GfxFile.Affine> _instrumentRest = new();
	int _instrumentShows = int.MinValue;

	/// <summary>How hurt each part is, from 0 (whole) to 100 (gone): the hull, the engine, the fuel tank, then each wheel.</summary>
	int[] HurtParts()
	{
		static int Of( float health ) => (int)MathF.Round( ( 1f - Math.Clamp( health, 0f, 1f ) ) * 100f );
		if ( !Damage.IsValid() ) return new int[3 + _wheels.Count];

		var all = new List<int> { Of( Damage.Hull ), Of( Damage.Engine ), Of( Damage.Tank ) };
		for ( int i = 0; i < _wheels.Count; i++ ) all.Add( Damage.TyreFlat( i ) ? 100 : 0 );
		return all.ToArray();
	}

	/// <summary>
	/// The damage lamps lit by how hurt the part each stands for is, and the picture of the vehicle coloured by the
	/// hull. An aircraft's lamps are its hull, its rotors and its engine; a vehicle on the ground's are its hull, engine,
	/// tank and then its wheels.
	/// </summary>
	void ShowHurt( MovieScreen screen, int[] hurts, int whole )
	{
		int hull = hurts[0], engine = hurts[1], tank = hurts[2];
		var lamps = Enumerable.Range( 1, 8 ).Select( i => screen.Root.FindAll( $"Indicator{i}" ).ToList() ).TakeWhile( x => x.Count > 0 ).ToList();

		for ( int i = 0; i < lamps.Count; i++ )
		{
			int value;
			if ( _definition.Moves == VehicleDefinition.Movement.Air )
				value = i == lamps.Count - 1 ? engine : hull;
			else if ( _definition.Moves == VehicleDefinition.Movement.Water )
				value = i == 0 ? hull : engine; // hull, then each engine
			else if ( _definition.Tracked )
				value = i == 1 ? engine : hull; // hull, engine, the two tracks and the gun: all but the engine go with the hull
			else
				value = i switch { 0 => hull, 1 => engine, 2 => tank, _ => i < hurts.Length ? hurts[i] : hull };

			foreach ( var lamp in lamps[i] ) lamp.Clip?.Hold( Math.Clamp( value, 0, lamp.Clip.Definition.Frames.Count - 1 ) );
		}

		// The picture of the vehicle: its pieces darken as the hull goes; one that opens on "on" counts its damage from there.
		for ( int i = 1; i <= 5; i++ )
			foreach ( var piece in screen.Root.FindAll( $"Damage{i}" ) )
			{
				if ( piece.Clip is null ) continue;
				int from = piece.Clip.Definition.Labels.TryGetValue( "on", out int on ) ? on : 0;
				piece.Clip.Hold( Math.Clamp( from + hull, 0, piece.Clip.Definition.Frames.Count - 1 ) );
			}
	}

	GfxFile.Affine RestOf( MovieClip.Item item )
	{
		if ( !_instrumentRest.TryGetValue( item, out var rest ) ) _instrumentRest[item] = rest = item.Matrix;
		return rest;
	}

	/// <summary>The stage width, in twips, after which a compass tape repeats itself: one turn round.</summary>
	static float TapeTurn( MovieClip tape )
	{
		float turn = 0f;
		foreach ( var same in tape.Items.Values.GroupBy( x => x.Character ) )
		{
			var xs = same.Select( x => x.Matrix.Tx ).OrderBy( x => x ).ToList();
			for ( int i = 1; i < xs.Count; i++ )
			{
				float gap = xs[i] - xs[i - 1];
				if ( gap > 200f && ( turn == 0f || gap < turn ) ) turn = gap;
			}
		}

		return turn;
	}

	void DriveInstruments( MovieScreen screen, CameraComponent camera, Turret turret, Rect placed, float k, int height )
	{
		if ( FromBehind ) return;

		var angles = WorldRotation.Angles();
		float compass = ( ( -angles.yaw ) % 360f + 360f ) % 360f;
		int changed = HashCode.Combine( (int)( compass * 4f ), (int)( angles.pitch * 4f ), (int)( angles.roll * 4f ), (int)MathF.Abs( Speed ), height );

		// The compass tape slides by one turn's width for one turn of the vehicle.
		foreach ( var tape in screen.Root.FindAll( "Heading" ) )
		{
			if ( tape.Clip is null ) continue;
			float turn = TapeTurn( tape.Clip );
			if ( turn <= 0f ) continue;
			var at = RestOf( tape );
			at.Tx -= compass / 360f * turn;
			tape.Matrix = at;
		}

		// The horizon tips against the roll and rides up and down with the pitch, by the steps of its ladder.
		foreach ( var horizon in screen.Root.FindAll( "Attitude" ) )
		{
			if ( horizon.Clip is null ) continue;
			var rung = horizon.Clip.Items.Values.FirstOrDefault( x => x.Name == "AttitudeLine" );
			if ( rung is null || MathF.Abs( rung.Matrix.Ty ) < 1f ) continue;
			float perDegree = MathF.Abs( rung.Matrix.Ty ) / 5f;

			var rest = RestOf( horizon );
			float lean = -angles.roll * MathF.PI / 180f;
			float c = MathF.Cos( lean ), s = MathF.Sin( lean );
			float drop = -angles.pitch * perDegree;
			horizon.Matrix = new GfxFile.Affine { A = c, B = s, C = -s, D = c, Tx = rest.Tx - s * drop, Ty = rest.Ty + c * drop };
		}

		// The dials, opened out to their last frame, turn their marks round by how fast it goes and how high it is.
		float pace = Math.Clamp( MathF.Abs( Speed ) / MathF.Max( _definition.TopSpeed, 1f ), 0f, 1f );
		float up = Math.Clamp( height / MathF.Max( _definition.FlyCeiling / GameMount.Scale, 1f ), 0f, 1f );
		foreach ( var (name, mark, share) in new[] { ("SpeedDial", "SpeedMark", pace), ("AltDial", "AltMark", up) } )
			foreach ( var dial in screen.Root.FindAll( name ) )
			{
				if ( dial.Clip is null ) continue;
				int last = dial.Clip.Definition.Frames.Count - 1;
				if ( dial.Clip.Frame != last ) dial.Clip.Hold( last );
				foreach ( var pointer in dial.Clip.Items.Values.Where( x => x.Name == mark ) )
				{
					var rest = RestOf( pointer );
					float turn = share * MathF.PI * 2f;
					float c = MathF.Cos( turn ), s = MathF.Sin( turn );
					pointer.Matrix = new GfxFile.Affine { A = rest.A * c - rest.B * s, B = rest.A * s + rest.B * c, C = rest.C * c - rest.D * s, D = rest.C * s + rest.D * c, Tx = rest.Tx, Ty = rest.Ty };
				}
			}

		// The aiming ring sits where the gun points, or for a fixed gun where the nose does.
		foreach ( var ring in screen.Root.FindAll( "Aim" ) )
		{
			if ( ring.Clip is null || !ring.Clip.Definition.Labels.ContainsKey( "on" ) ) continue;
			var rest = RestOf( ring );
			if ( MathF.Abs( rest.Tx ) > 1f || MathF.Abs( rest.Ty ) > 1f ) continue;
			if ( ring.Clip.Frame < ring.Clip.Definition.Labels["on"] ) ring.Clip.GotoLabel( "on", false );

			var aim = turret is not null && turret.Tip.IsValid() ? turret.Tip.WorldRotation : WorldRotation;
			var from = turret is not null && turret.Tip.IsValid() ? turret.Tip.WorldPosition : WorldPosition;
			// Where its round would land: the gun's own line, stopped by what it meets.
			var line = Scene.Trace.Ray( from, from + aim.Forward * 600f * GameMount.Scale ).IgnoreGameObjectHierarchy( GameObject )
				.WithoutTags( "trigger", "effect", "viewmodel", "player" ).Run();
			var point = line.Hit ? line.HitPosition : line.EndPosition;
			if ( Vector3.Dot( point - camera.WorldPosition, camera.WorldRotation.Forward ) <= 0f ) continue;

			var normal = camera.PointToScreenNormal( point );
			float x = ( normal.x * Screen.Width - placed.Left ) / k, y = ( normal.y * Screen.Height - placed.Top ) / k;
			var at = rest;
			at.Tx = x * 20f;
			at.Ty = y * 20f;
			ring.Matrix = at;
			changed = HashCode.Combine( changed, (int)x, (int)y );
		}

		if ( changed != _instrumentShows )
		{
			_instrumentShows = changed;
			screen.Touch();
		}
	}
}
