using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CrysisMount.Formats;

/// <summary>
/// One CryEngine .pak archive. These are plain zip files, stored or deflated, so only the central
/// directory is read up front and entries are pulled out on demand.
/// </summary>
public sealed class PakFile : IDisposable
{
	public readonly struct Entry
	{
		public readonly PakFile Pak;
		public readonly string Name;
		public readonly uint LocalHeader;
		public readonly int CompressedSize;
		public readonly int Size;
		public readonly ushort Method;

		public Entry( PakFile pak, string name, uint localHeader, int compressedSize, int size, ushort method )
		{
			Pak = pak;
			Name = name;
			LocalHeader = localHeader;
			CompressedSize = compressedSize;
			Size = size;
			Method = method;
		}

		public bool IsValid => Pak is not null;
		public byte[] Read() => Pak.Read( this );
		public byte[] ReadRange( int offset, int length ) => Pak.ReadRange( this, offset, length );
	}

	readonly Stream _stream;
	readonly object _lock = new();

	public string Name { get; }
	public List<Entry> Entries { get; } = new();

	public PakFile( string name, Stream stream )
	{
		Name = name;
		_stream = stream;
		ReadDirectory();
	}

	public void Dispose() => _stream.Dispose();

	/// <summary>
	/// Lower case, forward slashes, no leading slash: the form every lookup in the mount uses.
	/// </summary>
	public static string Normalize( string path )
	{
		if ( string.IsNullOrEmpty( path ) ) return string.Empty;
		return path.Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();
	}

	void ReadDirectory()
	{
		long length = _stream.Length;
		int tailSize = (int)Math.Min( length, 65557 );
		var tail = new byte[tailSize];
		_stream.Position = length - tailSize;
		ReadExactly( tail, 0, tailSize );

		int eocd = -1;
		for ( int i = tailSize - 22; i >= 0; i-- )
		{
			if ( tail[i] == 0x50 && tail[i + 1] == 0x4b && tail[i + 2] == 0x05 && tail[i + 3] == 0x06 )
			{
				eocd = i;
				break;
			}
		}

		if ( eocd < 0 ) throw new InvalidDataException( $"{Name} is not a zip archive" );

		int count = BitConverter.ToUInt16( tail, eocd + 10 );
		uint dirSize = BitConverter.ToUInt32( tail, eocd + 12 );
		uint dirOffset = BitConverter.ToUInt32( tail, eocd + 16 );

		var dir = new byte[dirSize];
		_stream.Position = dirOffset;
		ReadExactly( dir, 0, (int)dirSize );

		int p = 0;
		Entries.Capacity = count;
		// The count wraps at 65535 entries, so walk the directory by its size instead.
		while ( p + 46 <= dir.Length && BitConverter.ToUInt32( dir, p ) == 0x02014b50 )
		{
			ushort method = BitConverter.ToUInt16( dir, p + 10 );
			uint compressed = BitConverter.ToUInt32( dir, p + 20 );
			uint size = BitConverter.ToUInt32( dir, p + 24 );
			int nameLength = BitConverter.ToUInt16( dir, p + 28 );
			int extraLength = BitConverter.ToUInt16( dir, p + 30 );
			int commentLength = BitConverter.ToUInt16( dir, p + 32 );
			uint local = BitConverter.ToUInt32( dir, p + 42 );
			string name = Normalize( Encoding.ASCII.GetString( dir, p + 46, nameLength ) );
			p += 46 + nameLength + extraLength + commentLength;

			if ( name.Length == 0 || name[^1] == '/' ) continue;
			if ( compressed > int.MaxValue || size > int.MaxValue ) continue;

			Entries.Add( new Entry( this, name, local, (int)compressed, (int)size, method ) );
		}
	}

	void ReadExactly( byte[] buffer, int offset, int count )
	{
		while ( count > 0 )
		{
			int read = _stream.Read( buffer, offset, count );
			if ( read <= 0 ) throw new EndOfStreamException( Name );
			offset += read;
			count -= read;
		}
	}

	/// <summary>
	/// Read part of an entry. Stored entries are read straight from disk, which is what keeps opening
	/// a single sound out of a large sample bank cheap; deflated ones are inflated whole first.
	/// </summary>
	public byte[] ReadRange( Entry entry, int offset, int length )
	{
		if ( offset < 0 || length < 0 ) return Array.Empty<byte>();
		length = Math.Min( length, entry.Size - offset );
		if ( length <= 0 ) return Array.Empty<byte>();

		if ( entry.Method != 0 )
		{
			var whole = Read( entry );
			var part = new byte[length];
			Buffer.BlockCopy( whole, offset, part, 0, length );
			return part;
		}

		lock ( _lock )
		{
			var header = new byte[30];
			_stream.Position = entry.LocalHeader;
			ReadExactly( header, 0, 30 );
			if ( BitConverter.ToUInt32( header, 0 ) != 0x04034b50 ) throw new InvalidDataException( $"Bad local header for {entry.Name}" );

			int skip = BitConverter.ToUInt16( header, 26 ) + BitConverter.ToUInt16( header, 28 );
			_stream.Position = entry.LocalHeader + 30 + skip + offset;
			var raw = new byte[length];
			ReadExactly( raw, 0, length );
			return raw;
		}
	}

	public byte[] Read( Entry entry )
	{
		byte[] raw;
		lock ( _lock )
		{
			var header = new byte[30];
			_stream.Position = entry.LocalHeader;
			ReadExactly( header, 0, 30 );
			if ( BitConverter.ToUInt32( header, 0 ) != 0x04034b50 ) throw new InvalidDataException( $"Bad local header for {entry.Name}" );

			int skip = BitConverter.ToUInt16( header, 26 ) + BitConverter.ToUInt16( header, 28 );
			_stream.Position = entry.LocalHeader + 30 + skip;
			raw = new byte[entry.CompressedSize];
			ReadExactly( raw, 0, raw.Length );
		}

		return entry.Method switch
		{
			0 => raw,
			8 => Inflated( raw, entry.Size ),
			_ => throw new InvalidDataException( $"Unsupported zip method {entry.Method} for {entry.Name}" )
		};
	}

	/// <summary>
	/// A deflated entry at the size the archive gives. A few of the game's entries unpack to a handful of bytes more
	/// than that size (two ground pictures among them); the game reads only the size given, and so does this.
	/// </summary>
	static byte[] Inflated( byte[] raw, int size )
	{
		try
		{
			return Inflate.Decompress( raw, 0, raw.Length, size );
		}
		catch ( InvalidDataException )
		{
			var longer = Inflate.DecompressUpTo( raw, 0, raw.Length, size + 65536 );
			if ( longer.Length < size ) throw;
			if ( longer.Length == size ) return longer;
			var cut = new byte[size];
			Buffer.BlockCopy( longer, 0, cut, 0, size );
			return cut;
		}
	}
}
