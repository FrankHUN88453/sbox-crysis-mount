using System;
using System.Collections.Generic;
using System.Text;

namespace CrysisMount.Formats;

/// <summary>
/// An FMOD Designer event project (.fev), as the game ships one for each folder of its sounds. It says which recordings
/// each sound event plays: an event is a list of layers, each holding sound instances; each instance names a sound
/// definition; each definition is a list of recordings, a bank and the place in it. The names of events and groups are
/// kept in a table of strings at the end of the file.
///
/// Only what leads from an event to its recordings is read. Fields in between are stepped over by their known sizes,
/// and an event's end is found by the name of its category, which closes every event.
/// </summary>
public sealed class FevFile
{
	/// <summary>One recording an event may play: its bank (a file beside the project) and its place in that bank.</summary>
	public readonly record struct Wave( string Bank, int Index, string Name );

	/// <summary>Every event, by its path inside the project ("amb_natural_animals:ambience_at_the_first_camp"), lower case.</summary>
	public Dictionary<string, List<Wave>> Events { get; } = new( StringComparer.OrdinalIgnoreCase );

	readonly byte[] _data;
	int _at;

	FevFile( byte[] data ) => _data = data;

	/// <summary>Read a project, or null when it isn't one this reads.</summary>
	public static FevFile Read( byte[] data )
	{
		if ( data is null || data.Length < 16 || Encoding.ASCII.GetString( data, 0, 4 ) != "RIFF" ) return null;
		try
		{
			var file = new FevFile( data );
			return file.Parse() ? file : null;
		}
		catch ( Exception )
		{
			return null;
		}
	}

	bool Parse()
	{
		int body = Chunk( "LGCY", out int bodyLength );
		int table = Chunk( "STRR", out _ );
		if ( body < 0 || table < 0 ) return false;
		int end = body + bodyLength;
		var strings = Strings( table );

		_at = body;
		U32(); U32();
		Text(); // the project's name
		int bankCount = (int)U32();
		U32();
		var banks = new List<string>();
		for ( int i = 0; i < bankCount; i++ )
		{
			U32(); U32(); _at += 8; U32();
			banks.Add( Text() );
		}

		// Categories: each a name, four numbers and how many under it. Their paths close every event.
		var categories = new HashSet<string>( StringComparer.Ordinal );
		Category( null, categories );

		// The groups of events, with what each event spans.
		var spans = new List<(string Path, int Start, int End)>();
		uint groupCount = U32();
		for ( uint i = 0; i < groupCount; i++ ) Group( "", strings, categories, spans );

		// The sound definitions follow, after a block of definition settings this doesn't read: found by their first recording.
		var definitions = Definitions( body, end, strings, banks );
		if ( definitions is null ) return false;

		foreach ( var (path, start, stop) in spans )
		{
			var waves = new List<Wave>();
			foreach ( int index in Instances( start, stop, definitions.Count ) )
				waves.AddRange( definitions[index] );
			Events[path] = waves;
		}

		return true;
	}

	int Chunk( string id, out int length )
	{
		var tag = Encoding.ASCII.GetBytes( id );
		for ( int i = 12; i + 8 <= _data.Length; i++ )
		{
			if ( _data[i] != tag[0] || _data[i + 1] != tag[1] || _data[i + 2] != tag[2] || _data[i + 3] != tag[3] ) continue;
			length = BitConverter.ToInt32( _data, i + 4 );
			return i + 8;
		}
		length = 0;
		return -1;
	}

	List<string> Strings( int at )
	{
		int count = BitConverter.ToInt32( _data, at );
		int start = at + 4 + 4 * count;
		var list = new List<string>( count );
		for ( int i = 0; i < count; i++ )
		{
			int from = start + BitConverter.ToInt32( _data, at + 4 + 4 * i );
			int to = Array.IndexOf( _data, (byte)0, from );
			list.Add( Encoding.Latin1.GetString( _data, from, Math.Max( 0, to - from ) ) );
		}
		return list;
	}

	void Category( string path, HashSet<string> paths )
	{
		string name = Text();
		_at += 16;
		uint children = U32();
		string here = path is null ? "" : ( path.Length == 0 ? name : path + "/" + name );
		if ( here.Length > 0 ) paths.Add( here );
		for ( uint i = 0; i < children; i++ ) Category( here, paths );
	}

	void Group( string path, List<string> strings, HashSet<string> categories, List<(string, int, int)> spans )
	{
		string name = strings[(int)U32()];
		uint properties = U32();
		if ( properties != 0 ) throw new FormatException( "group properties" );
		uint subgroups = U32();
		uint events = U32();
		string here = path.Length == 0 ? name : path + ":" + name;

		for ( uint i = 0; i < events; i++ )
		{
			int start = _at;
			U32();
			string eventName = strings[(int)U32()];
			_at = EventEnd( start + 24, categories );
			spans.Add( (here + ":" + eventName, start, _at) );
		}

		for ( uint i = 0; i < subgroups; i++ ) Group( here, strings, categories, spans );
	}

	/// <summary>Just past the category name that closes the event starting before <paramref name="from"/>.</summary>
	int EventEnd( int from, HashSet<string> categories )
	{
		for ( int p = from; p + 8 < _data.Length; p++ )
		{
			int length = BitConverter.ToInt32( _data, p );
			if ( length < 3 || length > 64 || p + 4 + length > _data.Length || _data[p + 3 + length] != 0 ) continue;
			string text = Encoding.Latin1.GetString( _data, p + 4, length - 1 );
			if ( categories.Contains( text ) ) return p + 4 + length;
		}
		throw new FormatException( "event without a category" );
	}

	/// <summary>
	/// The table of sound definitions: a count, then for each its name, a kind, how many entries, and the entries -
	/// a recording (its file name, bank, place in the bank, length) or a stretch of silence.
	/// </summary>
	List<List<Wave>> Definitions( int body, int end, List<string> strings, List<string> banks )
	{
		int first = FirstRecording( body, end );
		if ( first < 0 ) return new List<List<Wave>>();

		// The table's count sits a header and an entry's head before the first recording, give or take silent entries.
		for ( int back = 24; back < 24 + 8 * 64; back += 8 )
		{
			int at = first - back;
			if ( at < body ) break;
			var found = TryDefinitions( at, strings, banks );
			if ( found is not null ) return found;
		}
		return null;
	}

	List<List<Wave>> TryDefinitions( int at, List<string> strings, List<string> banks )
	{
		try
		{
			_at = at;
			uint count = U32();
			if ( count == 0 || count > 20000 ) return null;
			var list = new List<List<Wave>>( (int)count );
			for ( uint i = 0; i < count; i++ )
			{
				uint name = U32(); U32(); uint entries = U32();
				if ( name >= strings.Count || entries > 10000 ) return null;
				var waves = new List<Wave>();
				for ( uint j = 0; j < entries; j++ )
				{
					uint kind = U32(); U32();
					if ( kind == 2 ) continue; // silence
					if ( kind != 0 ) return null;
					string file = Text();
					int bank = (int)U32(); int index = (int)U32(); U32();
					if ( bank < 0 || bank >= banks.Count ) return null;
					waves.Add( new Wave( banks[bank], index, file ) );
				}
				list.Add( waves );
			}
			return list;
		}
		catch ( Exception )
		{
			return null;
		}
	}

	int FirstRecording( int body, int end )
	{
		for ( int p = body; p + 8 < end; p++ )
		{
			int length = BitConverter.ToInt32( _data, p );
			if ( length < 6 || length > 255 || p + 4 + length > end || _data[p + 3 + length] != 0 ) continue;
			int dot = p + 4 + length - 5;
			if ( _data[dot] != '.' ) continue;
			string ext = Encoding.ASCII.GetString( _data, dot, 4 ).ToLowerInvariant();
			if ( ext != ".wav" && ext != ".mp3" && ext != ".ogg" && ext != ".aif" ) continue;
			bool printable = true;
			for ( int k = p + 4; k < p + 3 + length; k++ ) if ( _data[k] < 32 || _data[k] > 126 ) { printable = false; break; }
			if ( printable ) return p;
		}
		return -1;
	}

	/// <summary>
	/// The sound definitions an event's layers play. A layer's head is five 16 bit numbers, the fourth how many sound
	/// instances follow; each instance is 58 bytes: its definition (16 bit), start and length (fractions of the
	/// event), and closing that, a -1 eighteen bytes in. Layers are found by that shape.
	/// </summary>
	IEnumerable<int> Instances( int start, int end, int definitions )
	{
		int p = start + 24;
		while ( p + 70 < end )
		{
			int count = BitConverter.ToUInt16( _data, p + 6 );
			if ( count >= 1 && count <= 64 && p + 10 + 58 * count <= end )
			{
				var found = new int[count];
				bool all = true;
				for ( int k = 0; k < count && all; k++ )
				{
					found[k] = Instance( p + 10 + 58 * k, definitions );
					all = found[k] >= 0;
				}
				if ( all )
				{
					foreach ( int f in found ) yield return f;
					p += 10 + 58 * count;
					continue;
				}
			}
			p++;
		}
	}

	int Instance( int p, int definitions )
	{
		int definition = BitConverter.ToUInt16( _data, p );
		if ( definition >= definitions ) return -1;
		float start = BitConverter.ToSingle( _data, p + 2 );
		float length = BitConverter.ToSingle( _data, p + 6 );
		if ( !( start >= 0f && start <= 1f && length > 0f && length <= 1f ) ) return -1;
		if ( BitConverter.ToInt32( _data, p + 18 ) != -1 ) return -1;
		return definition;
	}

	uint U32()
	{
		uint value = BitConverter.ToUInt32( _data, _at );
		_at += 4;
		return value;
	}

	string Text()
	{
		int length = (int)U32();
		string text = length > 0 ? Encoding.Latin1.GetString( _data, _at, length - 1 ) : "";
		_at += length;
		return text;
	}
}
