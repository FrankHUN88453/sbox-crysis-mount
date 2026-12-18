using System;
using System.Collections.Generic;
using System.Linq;
using CrysisMount.Formats;
using Sandbox;
using Sandbox.Mounting;

namespace CrysisMount.Levels;

/// <summary>
/// The game's kinds of object that do something (barrels that leak or go off, gas bottles, things that break
/// or can be pushed about), from its library of object kinds, each to be spawned on its own and behaving as it
/// does where a level places it.
/// </summary>
public sealed class PropPrefab : ResourceLoader<GameMount>
{
	readonly string _title, _model;
	readonly PropInfo _info;

	PropPrefab( string title, string model, PropInfo info )
	{
		_title = title;
		_model = model;
		_info = info;
	}

	/// <summary>The kinds of object that behave as something more than scenery.</summary>
	static readonly HashSet<string> Behaving = new( StringComparer.OrdinalIgnoreCase ) { "DestroyableObject", "PressurizedObject", "RigidBodyEx" };

	public static int AddAll( GameMount mount, MountContext context )
	{
		var data = mount.ReadFile( "libs/entityarchetypes/props.xml" );
		var root = data is null ? null : XmlNode.Parse( data );
		if ( root is null ) return 0;

		var used = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var models = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		int count = 0;
		foreach ( var kind in root.Descendants( "EntityPrototype" ) )
		{
			if ( kind.Child( "Properties" ) is not { } described ) continue;
			var info = PropInfo.Read( described );
			// Plain objects come too when the game lets them be taken up in hand: they are meant to be thrown about.
			bool plainInHand = kind.Get( "Class", "" ).Equals( "BasicEntity", StringComparison.OrdinalIgnoreCase ) && info.Pickable;
			if ( !Behaving.Contains( kind.Get( "Class", "" ) ) && !plainInHand ) continue;
			if ( plainInHand ) info.RigidBody = true;
			if ( info.Model.Length == 0 || !mount.FileExists( info.Model ) ) continue;
			if ( !info.Model.EndsWith( ".cgf", StringComparison.OrdinalIgnoreCase ) && !info.Model.EndsWith( ".cga", StringComparison.OrdinalIgnoreCase ) ) continue;
			// Kinds that differ only in name share one model; the first stands for them.
			if ( !models.Add( PakFile.Normalize( info.Model ) ) ) continue;

			// "storage/local/barrels.full_metal_barrel_a": filed by the part after the dot.
			string name = kind.Get( "Name", "" );
			string shortName = name[( name.LastIndexOf( '.' ) + 1 )..].ToLowerInvariant();
			string path = $"props/{shortName}.prefab";
			if ( !used.Add( path ) ) continue;

			var loader = new PropPrefab( Title( shortName ), info.Model, info );
			loader.Tags.Add( "prop" );
			context.Add( ResourceType.PrefabFile, path, loader );
			count++;
		}
		return count;
	}

	static string Title( string name )
	{
		var words = name.Split( new[] { '_', ' ' }, StringSplitOptions.RemoveEmptyEntries );
		return string.Join( " ", words.Select( x => char.ToUpperInvariant( x[0] ) + x[1..] ) );
	}

	protected override object Load()
	{
		string modelPath = Host.AssetPath( GameMount.ModelPath( _model ) );
		var model = Model.Load( modelPath );

		var builder = new PrefabBuilder().WithName( Path )
			.WithMetadata( "Title", _title )
			.WithMetadata( "Group", Host.Title )
			.WithMetadata( "PreviewModel", modelPath );

		using ( builder.Scope() )
		{
			var root = new GameObject( false, _title );
			root.NetworkMode = NetworkMode.Object;
			root.AddComponent<ModelRenderer>().Model = model;
			root.AddComponent<ModelCollider>().Model = model;
			PropSetup.Apply( Host, root, model, _model, _info, true, 0f, LevelPrefab.DamageScale );
		}

		return builder.Create();
	}
}
