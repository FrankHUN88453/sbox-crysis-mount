using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;

namespace CrysisMount.Vehicles;

/// <summary>
/// The vehicle's own animations, read from the model's animation files and played when the game plays them: a rotor
/// turning with the engine's power, its blades fading into a blur; a propeller with the throttle; a steering wheel with
/// the steering; landing gear and doors closing in the air and opening on the ground; a VTOL's wings tipping with its
/// speed; a radar going round; a barrel recoiling as it fires.
/// </summary>
public sealed partial class MountVehicle
{
	/// <summary>A part drawn on its own so an animation can move it, and where it sits when nothing does.</summary>
	sealed class Moving
	{
		public string Part;
		public GameObject Drawn;
		public Vector3 Rest;
		/// <summary>The renderers of materials that fade with an animation's speed, and whether they fade out rather than in.</summary>
		public List<(ModelRenderer Shown, bool Inverted, VehicleDefinition.MotionState State)> Fading = new();
	}

	sealed class Playing
	{
		public VehicleDefinition.Motion Motion;
		public VehicleDefinition.MotionState State;
		/// <summary>How far into the state's clip, in seconds from its start, and how fast it plays.</summary>
		public float Time, Rate;
		/// <summary>Played backwards towards its start, as gear coming down again.</summary>
		public bool Back;
		public bool Active;
	}

	readonly List<Moving> _moving = new();
	readonly Dictionary<string, Playing> _playing = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, int> _fireTurn = new( StringComparer.OrdinalIgnoreCase );
	float _rotorPower, _airborneCheck;
	bool _airborne;

	/// <summary>The parts that move, drawn apart from the body; and every animation set where the game starts it.</summary>
	void BuildMotions( GameMount mount )
	{
		var fades = _definition.Motions.SelectMany( m => m.States ).Where( s => s.Fades.Count > 0 ).ToList();

		foreach ( var part in _definition.AnimatedParts )
		{
			var moving = new Moving { Part = part, Drawn = new GameObject( _shown, true, part ), Rest = Vector3.Zero };

			// A part whose materials fade as it speeds up is drawn in pieces, one for each such material.
			var state = fades.FirstOrDefault( s => s.Clip.Tracks.Any( t => _definition.MovedBy( part, new[] { t.Node } ) ) );
			if ( state is not null )
			{
				var named = state.Fades.Select( x => x.Material ).ToList();
				var rest = mount.LoadPart( _definition.ModelFile, part, _definition.Material, x => !named.Contains( x, StringComparer.OrdinalIgnoreCase ), "rest" );
				if ( Usable( rest ) ) moving.Drawn.AddComponent<ModelRenderer>().Model = rest;
				foreach ( var (material, inverted) in state.Fades )
				{
					var piece = mount.LoadPart( _definition.ModelFile, part, _definition.Material, x => x.Equals( material, StringComparison.OrdinalIgnoreCase ), material );
					if ( !Usable( piece ) ) continue;
					var shown = new GameObject( moving.Drawn, true, material ).AddComponent<ModelRenderer>();
					shown.Model = piece;
					moving.Fading.Add( (shown, inverted, state) );
				}
			}
			else
			{
				var model = mount.LoadPart( _definition.ModelFile, part, _definition.Material );
				if ( !Usable( model ) ) { moving.Drawn.Destroy(); continue; }
				moving.Drawn.AddComponent<ModelRenderer>().Model = model;
			}

			_moving.Add( moving );
		}

		// Parts of a gun an animation moves, as a barrel that recoils, are moved where the gun's mount carries them.
		var movers = new HashSet<string>( _definition.Motions.SelectMany( m => m.States ).SelectMany( s => s.Clip.Tracks ).Select( t => t.Node ), StringComparer.OrdinalIgnoreCase );
		foreach ( var turret in _turrets )
		{
			foreach ( var holder in new[] { turret.Turn, turret.Tip } )
			{
				if ( !holder.IsValid() ) continue;
				foreach ( var child in holder.Children )
				{
					if ( _moving.Any( x => x.Drawn == child ) || !_definition.Joints.ContainsKey( child.Name ) ) continue;
					if ( !_definition.MovedBy( child.Name, movers ) ) continue;
					_moving.Add( new Moving { Part = child.Name, Drawn = child, Rest = child.LocalPosition } );
				}
			}
		}

		foreach ( var motion in _definition.Motions )
		{
			var playing = new Playing { Motion = motion, State = motion.States[0] };
			string name = motion.Name.ToLowerInvariant();

			// A VTOL stands with its wings turned up, ready to lift; the gear starts down and the doors open.
			if ( name.StartsWith( "wings" ) )
			{
				playing.State = State( motion, "tovertical" ) ?? motion.States[0];
				playing.Time = playing.State.Clip.Duration;
				playing.Active = true;
			}
			else if ( name == "landinggears" && State( motion, "opened" ) is { } opened )
			{
				playing.State = opened;
				playing.Time = opened.Clip.Duration;
				playing.Active = true;
			}

			_playing[motion.Name] = playing;
		}
	}

	static bool Usable( Model model ) => model is not null && model.IsValid() && !model.IsError;

	static VehicleDefinition.MotionState State( VehicleDefinition.Motion motion, string name ) =>
		motion.States.FirstOrDefault( x => x.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>Plays what a gun's firing plays: each of its animations in turn, a barrel at a time.</summary>
	void PlayFireMotion( VehicleDefinition.Seat place )
	{
		if ( place?.FireMotions is not { Count: > 0 } list ) return;
		int turn = _fireTurn.GetValueOrDefault( place.Name );
		_fireTurn[place.Name] = turn + 1;

		if ( !_playing.TryGetValue( list[turn % list.Count], out var playing ) ) return;
		var state = playing.State;

		// A gun that spins as it fires keeps spinning while the trigger is held rather than starting over.
		if ( playing.Active && state.LoopedWhileHeld && playing.Time < state.Clip.Duration ) return;
		playing.Time = 0f;
		playing.Back = false;
		playing.Active = true;
	}

	void UpdateMotions()
	{
		if ( _playing.Count == 0 ) return;
		float dt = Time.Delta;

		// The rotor's power comes up over a few seconds once the engine runs and dies away when it stops.
		bool powered = Running && !Wrecked;
		_rotorPower = Math.Clamp( _rotorPower + ( powered ? dt / 3f : -dt / 5f ), 0f, 1f );

		_airborneCheck -= dt;
		if ( _airborneCheck <= 0f )
		{
			_airborneCheck = 0.2f;
			_airborne = _definition.Moves == VehicleDefinition.Movement.Air && powered && !Scene.Trace.Ray( WorldPosition, WorldPosition + Vector3.Down * 160f ).IgnoreGameObjectHierarchy( GameObject ).Run().Hit;
		}

		float top = MathF.Max( _definition.Moves == VehicleDefinition.Movement.Air ? _definition.FlyForward : _definition.TopSpeed, 1f );
		float pace = Math.Clamp( MathF.Abs( Speed ) / top, 0f, 1f );
		float steer = _definition.Moves == VehicleDefinition.Movement.Ground
			? Math.Clamp( _steer / 34f, -1f, 1f )
			: _body.IsValid() ? Math.Clamp( Vector3.Dot( _body.AngularVelocity, Vector3.Up ) / MathF.Max( _definition.SailTurn * MathF.PI / 180f, 0.1f ), -1f, 1f ) : 0f;

		foreach ( var playing in _playing.Values )
		{
			var motion = playing.Motion;
			string name = motion.Name.ToLowerInvariant();
			var state = playing.State;
			float length = state.Clip.Duration;

			switch ( name )
			{
				case "rotor":
					playing.Active = true;
					playing.Rate = state.SpeedMin + ( state.SpeedMax - state.SpeedMin ) * _rotorPower;
					break;

				case "propeller":
					playing.Active = true;
					playing.Rate = powered ? state.SpeedMin + ( state.SpeedMax - state.SpeedMin ) * pace : 0f;
					break;

				case "steeringwheel":
				case "rudders":
					// Not played but held: as far through as the wheel is turned, the middle being straight ahead.
					playing.Active = true;
					playing.Rate = 0f;
					playing.Time = length * ( 0.5f - 0.5f * steer );
					break;

				case "landinggears":
				case "passengerdoors":
				case "cockpitdoors":
				{
					// Closed in the air, open on the ground: the closing played forwards or back, or each its own way.
					var closing = State( motion, "closed" ) ?? state;
					var opening = State( motion, "opened" );
					if ( opening is not null && state != ( _airborne ? closing : opening ) )
					{
						playing.State = state = _airborne ? closing : opening;
						playing.Time = 0f;
						length = state.Clip.Duration;
					}
					playing.Active = true;
					playing.Back = opening is null && !_airborne;
					playing.Rate = state.Speed;
					break;
				}

				case "wings":
				case "wingsrear":
				{
					// Turned forwards once it flies fast, back up as it slows to hover.
					var horizontal = State( motion, "tohorizontal" );
					var vertical = State( motion, "tovertical" );
					var want = _airborne && pace > 0.35f ? horizontal : vertical;
					if ( want is not null && want != state )
					{
						playing.State = state = want;
						playing.Time = 0f;
						length = state.Clip.Duration;
					}
					playing.Active = true;
					playing.Rate = state.Speed;
					break;
				}

				default:
					// What loops of itself, as a radar, runs while the engine does; the rest wait to be fired.
					if ( state.Looped && !motion.Name.Contains( "fire", StringComparison.OrdinalIgnoreCase ) )
					{
						playing.Active = powered;
						playing.Rate = state.Speed;
					}
					else
					{
						playing.Rate = state.Speed;
					}
					break;
			}

			if ( !playing.Active ) continue;

			if ( state.Looped && length > 0f && name is not ( "steeringwheel" or "rudders" ) )
			{
				playing.Time = ( playing.Time + playing.Rate * dt ) % length;
			}
			else if ( name is not ( "steeringwheel" or "rudders" ) )
			{
				playing.Time = Math.Clamp( playing.Time + ( playing.Back ? -1f : 1f ) * playing.Rate * dt, 0f, length );
			}

			// The materials that fade with the speed: a rotor's blades go out of sight as its blur comes in.
			float share = state.SpeedMax > 0f ? Math.Clamp( playing.Rate / state.SpeedMax, 0f, 1f ) : 0f;
			foreach ( var moving in _moving )
			{
				foreach ( var (shown, inverted, fadeState) in moving.Fading )
				{
					if ( fadeState != state || !shown.IsValid() ) continue;
					float opacity = inverted ? 1f - share : share;
					shown.Enabled = inverted ? opacity > 0.3f : opacity > 0.02f;
					if ( !inverted ) shown.Tint = Color.White.WithAlpha( opacity );
				}
			}
		}

		Pose();
	}

	/// <summary>Every moved part where its animations put it, each carried by whatever moves what it hangs from.</summary>
	void Pose()
	{
		var moves = new Dictionary<string, (Rotation Turn, Vector3 Shift)>( StringComparer.OrdinalIgnoreCase );
		foreach ( var playing in _playing.Values )
		{
			if ( !playing.Active ) continue;
			var clip = playing.State.Clip;
			float t = clip.Start + playing.Time;
			foreach ( var track in clip.Tracks )
			{
				if ( !_definition.Joints.TryGetValue( track.Node, out var joint ) ) continue;
				moves[track.Node] = Move( track, joint, t );
			}
		}

		foreach ( var moving in _moving )
		{
			if ( !moving.Drawn.IsValid() ) continue;

			// Outermost first: what the part hangs from moves it after it has moved by itself.
			var turn = Rotation.Identity;
			var shift = Vector3.Zero;
			int depth = 0;
			for ( string at = moving.Part; at is not null && depth < 64; at = _definition.Joints.GetValueOrDefault( at )?.Parent, depth++ )
			{
				if ( !moves.TryGetValue( at, out var move ) ) continue;
				shift = move.Turn * shift + move.Shift;
				turn = move.Turn * turn;
			}

			moving.Drawn.LocalRotation = turn;
			moving.Drawn.LocalPosition = moving.Rest + shift;
		}
	}

	/// <summary>
	/// How an animation moves one node away from where the model has it, as a turn about the node's own point and a
	/// shift, both in the vehicle's own space.
	/// </summary>
	static (Rotation Turn, Vector3 Shift) Move( AnmFile.Track track, VehicleDefinition.Joint joint, float t )
	{
		var worldTurn = joint.Turn;
		var turn = Rotation.Identity;
		if ( track.Turns )
		{
			// The turn away from how the model has it, in the node's own terms, seen from the vehicle. The model is the
			// rest: an animation file's own starting turn is only where that animation begins.
			// The animation file writes its turns the other way about from the model's matrices, hence the conjugate.
			var local = System.Numerics.Quaternion.Inverse( joint.Local ) * System.Numerics.Quaternion.Conjugate( AnmFile.RotationAt( track, t ) );
			turn = GameMount.ToSceneRotation( worldTurn * local * System.Numerics.Quaternion.Inverse( worldTurn ) );
		}

		var shift = Vector3.Zero;
		if ( track.Moves )
		{
			// The file keeps where the node is in centimetres, in its parent's terms.
			var parentTurn = worldTurn * System.Numerics.Quaternion.Inverse( joint.Local );
			var by = System.Numerics.Vector3.Transform( ( AnmFile.PositionAt( track, t ) - track.RestPosition ) * 0.01f, parentTurn );
			shift = GameMount.ToScene( by );
		}

		// Turning about the node's own point rather than the vehicle's middle.
		var pivot = joint.Pivot;
		return (turn, pivot - turn * pivot + shift);
	}
}
