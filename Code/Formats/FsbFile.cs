using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CrysisMount.Formats;

/// <summary>
/// An FMOD sample bank, FSB4 or FSB5. Lists the samples and turns each into something a regular
/// decoder reads: a 16 bit WAV for the PCM and IMA ADPCM ones, a clean MP3 stream for the MPEG ones.
/// </summary>
public sealed class FsbFile
{
	public enum Codec { Unknown, Pcm8, Pcm16, ImaAdpcm, Mpeg }

	public sealed class Sample
	{
		public string Name;
		public Codec Codec;
		public int Frequency;
		public int Channels;
		public int SampleCount;
		public int DataOffset;
		public int DataLength;
		public bool Looping;
	}

	static readonly int[] Frequencies = { 0, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000 };

	static readonly int[] StepTable =
	{
		7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37, 41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143,
		157, 173, 190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658, 724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552,
		1707, 1878, 2066, 2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487,
		12635, 13899, 15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767
	};

	static readonly int[] IndexTable = { -1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8 };

	static readonly int[] Mpeg1Bitrates = { 0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0 };
	static readonly int[] Mpeg1Layer2Bitrates = { 0, 32, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 384, 0 };
	static readonly int[] Mpeg2Bitrates = { 0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0 };
	static readonly int[] MpegRates = { 44100, 48000, 32000, 0 };

	public List<Sample> Samples { get; } = new();

	/// <summary>
	/// Where sample data starts in the file. Sample offsets are relative to this.
	/// </summary>
	public int DataStart { get; private set; }

	/// <summary>
	/// How many bytes from the start of the file <see cref="Read"/> needs, given its first 24 bytes.
	/// </summary>
	public static int HeaderLength( byte[] first )
	{
		if ( first is null || first.Length < 24 || first[0] != 'F' || first[1] != 'S' || first[2] != 'B' ) return 0;
		if ( first[3] == '5' ) return (BitConverter.ToInt32( first, 4 ) == 0 ? 64 : 60) + BitConverter.ToInt32( first, 12 ) + BitConverter.ToInt32( first, 16 );
		if ( first[3] == '4' ) return 48 + BitConverter.ToInt32( first, 8 );
		return 0;
	}

	/// <summary>
	/// Parse the headers. <paramref name="data"/> only has to hold <see cref="HeaderLength"/> bytes.
	/// </summary>
	public static FsbFile Read( byte[] data )
	{
		int headerLength = HeaderLength( data );
		if ( headerLength <= 0 || headerLength > data.Length ) return null;
		return data[3] == '5' ? ReadFsb5( data ) : ReadFsb4( data );
	}

	static FsbFile ReadFsb4( byte[] data )
	{
		int count = BitConverter.ToInt32( data, 4 );
		int headersSize = BitConverter.ToInt32( data, 8 );
		uint bankFlags = BitConverter.ToUInt32( data, 20 );
		bool aligned = (bankFlags & 0x40) != 0;

		var fsb = new FsbFile { DataStart = 48 + headersSize };
		int p = 48;
		int offset = 0;
		for ( int i = 0; i < count; i++ )
		{
			if ( p + 80 > data.Length ) break;
			int size = BitConverter.ToUInt16( data, p );
			if ( size < 80 ) break;

			int end = p + 2;
			while ( end < p + 32 && data[end] != 0 ) end++;

			uint mode = BitConverter.ToUInt32( data, p + 48 );
			var sample = new Sample
			{
				Name = Encoding.ASCII.GetString( data, p + 2, end - (p + 2) ),
				SampleCount = BitConverter.ToInt32( data, p + 32 ),
				DataLength = BitConverter.ToInt32( data, p + 36 ),
				Frequency = BitConverter.ToInt32( data, p + 52 ),
				Channels = Math.Max( 1, (int)BitConverter.ToUInt16( data, p + 62 ) ),
				Looping = (mode & 0x2) != 0,
				DataOffset = offset
			};

			if ( (mode & 0x200) != 0 ) sample.Codec = Codec.Mpeg;
			else if ( (mode & 0x00400000) != 0 ) sample.Codec = Codec.ImaAdpcm;
			else if ( (mode & 0x8) != 0 ) sample.Codec = Codec.Pcm8;
			else sample.Codec = Codec.Pcm16;

			if ( sample.Frequency <= 0 ) sample.Frequency = 44100;
			if ( string.IsNullOrEmpty( sample.Name ) ) sample.Name = $"sample_{i:000}";
			fsb.Samples.Add( sample );

			offset += sample.DataLength;
			if ( aligned && offset % 32 != 0 ) offset += 32 - offset % 32;
			p += size;
		}

		return fsb;
	}

	static FsbFile ReadFsb5( byte[] data )
	{
		int version = BitConverter.ToInt32( data, 4 );
		int count = BitConverter.ToInt32( data, 8 );
		int headersSize = BitConverter.ToInt32( data, 12 );
		int namesSize = BitConverter.ToInt32( data, 16 );
		int dataSize = BitConverter.ToInt32( data, 20 );
		int mode = BitConverter.ToInt32( data, 24 );
		int headerSize = version == 0 ? 64 : 60;

		var codec = mode switch
		{
			1 => Codec.Pcm8,
			2 => Codec.Pcm16,
			7 => Codec.ImaAdpcm,
			11 => Codec.Mpeg,
			_ => Codec.Unknown
		};

		var fsb = new FsbFile { DataStart = headerSize + headersSize + namesSize };

		int p = headerSize;
		for ( int i = 0; i < count; i++ )
		{
			ulong raw = BitConverter.ToUInt64( data, p );
			p += 8;

			bool more = (raw & 1) != 0;
			int frequency = (int)((raw >> 1) & 0xF);
			var sample = new Sample
			{
				Codec = codec,
				Frequency = frequency < Frequencies.Length ? Frequencies[frequency] : 44100,
				Channels = (int)((raw >> 5) & 1) + 1,
				DataOffset = (int)((raw >> 6) & 0x0FFFFFFF) * 16,
				SampleCount = (int)((raw >> 34) & 0x3FFFFFFF)
			};

			while ( more )
			{
				uint chunk = BitConverter.ToUInt32( data, p );
				p += 4;
				more = (chunk & 1) != 0;
				int size = (int)((chunk >> 1) & 0xFFFFFF);
				int type = (int)((chunk >> 25) & 0x7F);

				if ( type == 1 && size >= 1 ) sample.Channels = data[p];
				else if ( type == 2 && size >= 4 ) sample.Frequency = BitConverter.ToInt32( data, p );
				else if ( type == 3 && size >= 8 )
				{
					// A loop that only covers the whole sample is how one-shots are stored too, so only
					// trust it when the name says so.
					sample.Looping = BitConverter.ToInt32( data, p + 4 ) > BitConverter.ToInt32( data, p );
				}

				p += size;
			}

			if ( sample.Frequency <= 0 ) sample.Frequency = 44100;
			fsb.Samples.Add( sample );
		}

		for ( int i = 0; i < fsb.Samples.Count; i++ )
		{
			int next = i + 1 < fsb.Samples.Count ? fsb.Samples[i + 1].DataOffset : dataSize;
			fsb.Samples[i].DataLength = Math.Max( 0, next - fsb.Samples[i].DataOffset );
		}

		int names = headerSize + headersSize;
		for ( int i = 0; i < fsb.Samples.Count; i++ )
		{
			string name = null;
			if ( namesSize >= (i + 1) * 4 )
			{
				int start = names + BitConverter.ToInt32( data, names + i * 4 );
				int end = start;
				while ( end < data.Length && end < names + namesSize && data[end] != 0 ) end++;
				if ( start >= names && end > start ) name = Encoding.ASCII.GetString( data, start, end - start );
			}

			var sample = fsb.Samples[i];
			sample.Name = string.IsNullOrEmpty( name ) ? $"sample_{i:000}" : name;
			// A single shot cut out of a firing loop keeps "loop" in its name and the loop marks, but is played once.
			sample.Looping = sample.Looping && sample.Name.Contains( "loop", StringComparison.OrdinalIgnoreCase )
				&& !sample.Name.Contains( "single", StringComparison.OrdinalIgnoreCase );
		}

		return fsb;
	}

	/// <summary>
	/// Decode a sample from its own bytes (<see cref="Sample.DataLength"/> of them, starting at
	/// <see cref="DataStart"/> plus <see cref="Sample.DataOffset"/>). Returns a WAV or an MP3 file, or null.
	/// </summary>
	public static byte[] Decode( Sample sample, byte[] data, out bool isMp3 )
	{
		isMp3 = false;
		if ( data is null || data.Length == 0 ) return null;

		switch ( sample.Codec )
		{
			case Codec.Mpeg:
				isMp3 = true;
				return CleanMpeg( data );

			case Codec.Pcm16:
				{
					var pcm = new short[data.Length / 2];
					Buffer.BlockCopy( data, 0, pcm, 0, pcm.Length * 2 );
					return WriteWav( pcm, sample.Channels, sample.Frequency );
				}

			case Codec.Pcm8:
				{
					var pcm = new short[data.Length];
					for ( int i = 0; i < data.Length; i++ ) pcm[i] = (short)((data[i] - 128) << 8);
					return WriteWav( pcm, sample.Channels, sample.Frequency );
				}

			case Codec.ImaAdpcm:
				return WriteWav( DecodeIma( data, sample.Channels, sample.SampleCount ), sample.Channels, sample.Frequency );

			default:
				return null;
		}
	}

	/// <summary>
	/// FMOD pads MPEG frames to a multiple of four bytes. Walk the frames and drop everything between them.
	/// </summary>
	static byte[] CleanMpeg( byte[] data )
	{
		var output = new byte[data.Length];
		int written = 0;
		int p = 0;

		while ( p + 4 <= data.Length )
		{
			int length = FrameLength( data, p );
			if ( length <= 0 )
			{
				p++;
				continue;
			}

			if ( p + length > data.Length ) break;
			Buffer.BlockCopy( data, p, output, written, length );
			written += length;
			p += length;
		}

		if ( written == 0 ) return null;
		Array.Resize( ref output, written );
		return output;
	}

	static int FrameLength( byte[] d, int p )
	{
		if ( d[p] != 0xFF || (d[p + 1] & 0xE0) != 0xE0 ) return 0;

		int version = (d[p + 1] >> 3) & 3;   // 3 = MPEG1, 2 = MPEG2, 0 = MPEG2.5
		int layer = (d[p + 1] >> 1) & 3;     // 1 = layer III, 2 = layer II
		int bitrateIndex = (d[p + 2] >> 4) & 0xF;
		int rateIndex = (d[p + 2] >> 2) & 3;
		int padding = (d[p + 2] >> 1) & 1;
		if ( version == 1 || (layer != 1 && layer != 2) || bitrateIndex == 0 || bitrateIndex == 15 || rateIndex == 3 ) return 0;

		int rate = MpegRates[rateIndex];
		if ( version == 2 ) rate /= 2;
		else if ( version == 0 ) rate /= 4;

		if ( layer == 2 )
		{
			int kbps = version == 3 ? Mpeg1Layer2Bitrates[bitrateIndex] : Mpeg2Bitrates[bitrateIndex];
			return 144 * kbps * 1000 / rate + padding;
		}

		int bitrate = (version == 3 ? Mpeg1Bitrates[bitrateIndex] : Mpeg2Bitrates[bitrateIndex]) * 1000;
		return (version == 3 ? 144 : 72) * bitrate / rate + padding;
	}

	static short[] DecodeIma( byte[] data, int channels, int sampleCount )
	{
		const int samplesPerBlock = 64;
		int blockSize = 36 * channels;
		int blocks = data.Length / blockSize;
		int total = Math.Min( sampleCount > 0 ? sampleCount : int.MaxValue, blocks * samplesPerBlock );
		var pcm = new short[total * channels];

		for ( int block = 0; block < blocks; block++ )
		{
			int frame = block * blockSize;
			int baseSample = block * samplesPerBlock;
			if ( baseSample >= total ) break;

			for ( int ch = 0; ch < channels; ch++ )
			{
				int predictor = (short)(data[frame + ch * 4] | (data[frame + ch * 4 + 1] << 8));
				int index = Math.Clamp( (int)data[frame + ch * 4 + 2], 0, 88 );

				pcm[baseSample * channels + ch] = (short)predictor;

				// Nibbles come in four byte groups, one group per channel in turn. The last nibble of a block is unused.
				for ( int i = 0; i < samplesPerBlock - 1; i++ )
				{
					int at = baseSample + 1 + i;
					if ( at >= total ) break;

					int offset = frame + 4 * channels + 4 * ch + 4 * channels * (i / 8) + (i % 8) / 2;
					int nibble = (data[offset] >> ((i & 1) * 4)) & 0xF;

					int step = StepTable[index];
					int diff = step >> 3;
					if ( (nibble & 1) != 0 ) diff += step >> 2;
					if ( (nibble & 2) != 0 ) diff += step >> 1;
					if ( (nibble & 4) != 0 ) diff += step;
					if ( (nibble & 8) != 0 ) diff = -diff;

					predictor = Math.Clamp( predictor + diff, short.MinValue, short.MaxValue );
					index = Math.Clamp( index + IndexTable[nibble], 0, 88 );
					pcm[at * channels + ch] = (short)predictor;
				}
			}
		}

		return pcm;
	}

	static byte[] WriteWav( short[] pcm, int channels, int frequency )
	{
		int dataBytes = pcm.Length * 2;
		var wav = new byte[44 + dataBytes];
		using var stream = new MemoryStream( wav );
		using var writer = new BinaryWriter( stream );
		writer.Write( Encoding.ASCII.GetBytes( "RIFF" ) );
		writer.Write( 36 + dataBytes );
		writer.Write( Encoding.ASCII.GetBytes( "WAVEfmt " ) );
		writer.Write( 16 );
		writer.Write( (short)1 );
		writer.Write( (short)channels );
		writer.Write( frequency );
		writer.Write( frequency * channels * 2 );
		writer.Write( (short)(channels * 2) );
		writer.Write( (short)16 );
		writer.Write( Encoding.ASCII.GetBytes( "data" ) );
		writer.Write( dataBytes );
		writer.Flush();
		Buffer.BlockCopy( pcm, 0, wav, 44, dataBytes );
		return wav;
	}
}

