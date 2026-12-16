using System;
using System.Collections.Generic;
using CrysisMount.Formats;
using static CrysisMount.Formats.GfxFile;

namespace CrysisMount.Hud;

/// <summary>
/// One playing copy of a clip out of a vector movie the installed game keeps a screen in: which frame it is
/// on and what stands at each depth. The scripts in those files can't be run, so nothing moves by itself
/// beyond the timeline; whoever shows the movie sends its named parts to the frame or text they should show.
/// </summary>
public sealed class MovieClip
{
	public sealed class Item
	{
		public int Depth, Character, ClipDepth;
		public Affine Matrix = Affine.Identity;
		public Rgba Multiply = Rgba.White;
		public string Name;

		/// <summary>The playing clip, when what stands here is one.</summary>
		public MovieClip Clip;

		/// <summary>Text to show in place of what the file holds, when what stands here is a text field.</summary>
		public string Text;

		public bool Hidden;
	}

	public readonly GfxFile Movie;
	public readonly Clip Definition;
	public readonly SortedDictionary<int, Item> Items = new();

	public int Frame { get; private set; } = -1;
	public bool Playing { get; set; } = true;

	public MovieClip( GfxFile movie, Clip definition )
	{
		Movie = movie;
		Definition = definition;
		Goto( 0 );
	}

	/// <summary>Go to a frame, building up what stands where from the frames before it.</summary>
	public void Goto( int frame )
	{
		if ( Definition.Frames.Count == 0 ) return;
		frame = Math.Clamp( frame, 0, Definition.Frames.Count - 1 );
		if ( frame == Frame ) return;

		if ( frame < Frame )
		{
			Items.Clear();
			Frame = -1;
		}

		for ( int f = Frame + 1; f <= frame; f++ )
			foreach ( var placement in Definition.Frames[f] ) Apply( placement );

		Frame = frame;
		if ( Definition.Stops.Contains( frame ) ) Playing = false;
	}

	/// <summary>Go to a frame and stay there.</summary>
	public void Hold( int frame )
	{
		Goto( frame );
		Playing = false;
	}

	/// <summary>Go to a named frame; plays on from there unless the frame stops itself. False when there is no such name.</summary>
	public bool GotoLabel( string label, bool play = true )
	{
		if ( !Definition.Labels.TryGetValue( label, out int frame ) ) return false;
		Playing = play;
		Goto( frame );
		return true;
	}

	void Apply( Placement placement )
	{
		if ( placement.Remove )
		{
			Items.Remove( placement.Depth );
			return;
		}

		Items.TryGetValue( placement.Depth, out var item );
		bool swap = item is not null && placement.Character >= 0 && placement.Character != item.Character;

		if ( item is null || !placement.Move )
		{
			if ( placement.Character < 0 ) return;
			item = new Item { Depth = placement.Depth };
			Items[placement.Depth] = item;
			swap = true;
		}

		if ( swap )
		{
			item.Character = placement.Character;
			item.Clip = Movie.Clips.TryGetValue( placement.Character, out var clip ) ? new MovieClip( Movie, clip ) : null;
		}

		if ( placement.Matrix.HasValue ) item.Matrix = placement.Matrix.Value;
		if ( placement.Multiply.HasValue ) item.Multiply = placement.Multiply.Value;
		if ( placement.Name is not null ) item.Name = placement.Name;
		if ( placement.ClipDepth > 0 ) item.ClipDepth = placement.ClipDepth;
	}

	/// <summary>Move on by one frame of the movie, in this clip and everything standing in it. True when anything changed.</summary>
	public bool Step()
	{
		bool changed = false;
		if ( Playing && Definition.Frames.Count > 1 )
		{
			int next = Frame + 1 >= Definition.Frames.Count ? 0 : Frame + 1;
			Goto( next );
			changed = true;
		}

		foreach ( var item in Items.Values )
			if ( item.Clip is not null && item.Clip.Step() ) changed = true;

		return changed;
	}

	/// <summary>The first thing by this name, here or in anything standing here. A path such as "Ammo/MagAmmo" narrows it down.</summary>
	public Item Find( string path )
	{
		int slash = path.IndexOf( '/' );
		string name = slash < 0 ? path : path[..slash];
		var found = FindNamed( name );
		if ( found is null || slash < 0 ) return found;
		return found.Clip?.Find( path[( slash + 1 )..] );
	}

	Item FindNamed( string name )
	{
		foreach ( var item in Items.Values )
			if ( string.Equals( item.Name, name, StringComparison.OrdinalIgnoreCase ) ) return item;

		foreach ( var item in Items.Values )
		{
			var deeper = item.Clip?.FindNamed( name );
			if ( deeper is not null ) return deeper;
		}

		return null;
	}

	/// <summary>Every thing by this name, however deep.</summary>
	public IEnumerable<Item> FindAll( string name )
	{
		foreach ( var item in Items.Values )
		{
			if ( string.Equals( item.Name, name, StringComparison.OrdinalIgnoreCase ) ) yield return item;
			if ( item.Clip is null ) continue;
			foreach ( var deeper in item.Clip.FindAll( name ) ) yield return deeper;
		}
	}
}
