using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;

namespace CrysisMount.Vehicles;

public sealed partial class VehicleDefinition
{
	/// <summary>
	/// The vehicle's animations as its description lists them, each with the model's own animation file beside the
	/// model, and the model's nodes they move.
	/// </summary>
	static void ReadMotions( GameMount mount, XmlNode root, VehicleDefinition found )
	{
		if ( string.IsNullOrEmpty( found.ModelFile ) ) return;

		try
		{
			var shape = new CgfFile( mount.ReadFile( found.ModelFile ) );
			foreach ( var helper in shape.Helpers )
			{
				if ( string.IsNullOrEmpty( helper.Name ) || found.Joints.ContainsKey( helper.Name ) ) continue;
				System.Numerics.Matrix4x4.Decompose( helper.Transform, out _, out var turn, out _ );
				found.Joints[helper.Name] = new Joint { Name = helper.Name, Parent = NullIfEmpty( helper.ParentName ), Pivot = GameMount.ToScene( helper.Transform.Translation ), Turn = turn };
			}
			foreach ( var part in shape.Parts )
			{
				if ( string.IsNullOrEmpty( part.NodeName ) ) continue;
				System.Numerics.Matrix4x4.Decompose( part.World, out _, out var turn, out _ );
				found.Joints[part.NodeName] = new Joint { Name = part.NodeName, Parent = NullIfEmpty( part.ParentName ), Pivot = GameMount.ToScene( part.World.Translation ), Turn = turn, Mesh = true };
			}
		}
		catch ( Exception )
		{
			return;
		}

		foreach ( var joint in found.Joints.Values )
		{
			var parent = joint.Parent is null ? null : found.Joints.GetValueOrDefault( joint.Parent );
			joint.Local = parent is null ? joint.Turn : System.Numerics.Quaternion.Normalize( System.Numerics.Quaternion.Inverse( parent.Turn ) * joint.Turn );
		}

		// The model's animations lie beside it, each named for the model and then as the description names it.
		string folder = found.ModelFile[..Math.Max( 0, found.ModelFile.LastIndexOf( '/' ) )];
		string stem = System.IO.Path.GetFileNameWithoutExtension( found.ModelFile );
		var files = mount.FilesIn( folder, ".anm" ).ToList();

		AnmFile Clip( string named )
		{
			named = named?.Trim().TrimEnd( '.' );
			if ( string.IsNullOrEmpty( named ) ) return null;
			string Base( string f ) => System.IO.Path.GetFileNameWithoutExtension( f );
			string file = files.FirstOrDefault( x => Base( x ).Equals( stem + "_" + named, StringComparison.OrdinalIgnoreCase ) )
				?? files.FirstOrDefault( x => Base( x ).EndsWith( "_" + named, StringComparison.OrdinalIgnoreCase ) || Base( x ).Equals( named, StringComparison.OrdinalIgnoreCase ) );
			if ( file is null ) return null;
			try
			{
				var clip = new AnmFile( mount.ReadFile( file ) );
				return clip.Tracks.Count > 0 ? clip : null;
			}
			catch ( Exception )
			{
				return null;
			}
		}

		var list = root.Descendants( "Animations" ).SelectMany( x => x.ChildrenNamed( "Animation" ) );
		foreach ( var each in list )
		{
			var motion = new Motion { Name = each.Get( "name", "" ) };
			foreach ( var state in each.Descendants( "State" ) )
			{
				var clip = Clip( state.Get( "animation" ) );
				if ( clip is null ) continue;
				var made = new MotionState
				{
					Name = state.Get( "name", "" ),
					Clip = clip,
					Looped = state.Get( "isLooped", "0" ) == "1",
					LoopedWhileHeld = state.Get( "isLoopedEx", "0" ) == "1",
					Speed = state.GetFloat( "speedDefault", 1f ),
					SpeedMin = state.GetFloat( "speedMin", 1f ),
					SpeedMax = state.GetFloat( "speedMax", 1f ),
				};
				foreach ( var fade in state.Descendants( "Material" ) )
					if ( fade.Get( "name" ) is { Length: > 0 } material && fade.Get( "setting", "" ).Equals( "opacity", StringComparison.OrdinalIgnoreCase ) )
						made.Fades.Add( (material, fade.Get( "invertValue", "0" ) == "1") );
				motion.States.Add( made );
			}
			if ( motion.States.Count > 0 && motion.Name.Length > 0 ) found.Motions.Add( motion );
		}

		// Every part an animation moves, or that hangs beneath one it moves, is drawn apart from the body, unless
		// it is already drawn apart as a wheel, a needle or part of a gun.
		var moved = new HashSet<string>( found.Motions.SelectMany( x => x.States ).SelectMany( x => x.Clip.Tracks ).Select( x => x.Node ), StringComparer.OrdinalIgnoreCase );
		var apart = new HashSet<string>( found.WheelParts.Concat( found.HiddenParts ).Concat( found.Dials.Select( x => x.Part ) )
			.Concat( found.Seats.Where( x => x.Gunner ).SelectMany( x => x.TurnParts.Concat( x.TipParts ) ) ), StringComparer.OrdinalIgnoreCase );
		foreach ( var joint in found.Joints.Values )
		{
			if ( !joint.Mesh || apart.Contains( joint.Name ) ) continue;
			if ( found.MovedBy( joint.Name, moved ) ) found.AnimatedParts.Add( joint.Name );
		}
	}

	static string NullIfEmpty( string text ) => string.IsNullOrEmpty( text ) ? null : text;

	/// <summary>Whether a node or anything it hangs from is among these.</summary>
	public bool MovedBy( string node, ICollection<string> movers )
	{
		int depth = 0;
		for ( string at = node; at is not null && depth < 64; at = Joints.GetValueOrDefault( at )?.Parent, depth++ )
			if ( movers.Contains( at ) ) return true;
		return false;
	}
}
