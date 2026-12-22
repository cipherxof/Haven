# Working on maps with agents

`HavenStudio.Mcp` is a server for the [Model Context Protocol](https://modelcontextprotocol.io). It lets an agent such as
Claude Code open a stage, look around in it, change it and save it. It runs the editors of Haven without a window, so
edits are checked, undone and saved exactly as in Haven.

## Setting it up

```sh
dotnet publish HavenStudio.Mcp -c Release -o ~/haven-mcp
claude mcp add haven -- dotnet ~/haven-mcp/HavenStudio.Mcp.dll
```

Other clients need the same command, `dotnet` with the full path of `HavenStudio.Mcp.dll`. They start the server
themselves and talk to it over its standard streams.

The server reads the game and the game folder from Haven's preferences, and never changes them. Without a game folder it
can still open stages, but it does not know the shared models and those of other stages.

## What an agent can do

| Tools | For |
| --- | --- |
| `list_stages`, `open_stage`, `get_stage`, `save_stage` | Finding, opening and saving a stage |
| `list_objects`, `place_object`, `edit_object`, `duplicate_object`, `delete_object` | Models that the script places |
| `find_ground` | The heights of floors, roofs and models at a point |
| `list_markers`, `add_marker`, `edit_marker`, `delete_marker`, `copy_markers` | The named places in the GEOM (effects in Haven) |
| `list_collision`, `edit_collision`, `export_collision`, `import_collision` | What collision is made of, and its shape as glTF |
| `list_lights`, `add_light`, `edit_light`, `delete_light` | Lights of `.lt2` and `.lt3` files |
| `list_nodes`, `edit_node`, `link_nodes`, `generate_navigation` | Where bots walk (`.zon` and `.nv2`) |
| `list_models`, `import_model` | Models of the stage, and copying one from another stage |
| `list_textures`, `export_textures`, `import_textures`, `delete_texture` | Textures as `.dds` files |
| `list_procs`, `read_script`, `search_script`, `edit_script` | The script as GCL text |
| `list_files`, `export_files`, `write_files`, `delete_files`, `restore_files` | Every file of the stage, also inside archives |
| `undo`, `redo` | Every call of a tool is one step |

The file tools are for everything that has no tool of its own. They read and write single files in `.dar` and `.qar`
archives as well as whole archives, and unpack `.dlz` files. New files are added to `data.cnf` when files of their kind
are listed there. A file that Haven cannot read is refused.

There are no pictures of the scene. An agent has to compare numbers, or ask you to look.

## What to know

- **Nothing is written before `save_stage`.** Edits that are not saved are lost when the server stops.
- Haven keeps the originals of stages inside the game folder before their first change. **Restore original files…** in
  Haven or `restore_files` brings them back. Work on a copy of any other stage. The copy needs a folder with the same
  name, because the key of encrypted stages is made of it.
- `save_stage` refuses to overwrite a file that another program changed since the stage was opened. **Haven itself
  only checks that for files that are changed in memory.** When a stage is open in both, open it again in Haven after the
  agent saved it.
- A script edit clears the undo history and gives all objects new ids. So does replacing the open script, GEOM, lights or
  navigation as a whole.
- `generate_navigation` gives nodes only to the largest connected area with even floors. On rough ground these can be
  very few.

## How it is built

- `HavenStudio.Mcp` is the program that agents start. `EditorThread` runs the editors there on one thread.
- The tools are in `HavenStudio/Mcp`. The classes in `Tools` throw a `ToolException` with a text for the agent when
  something is not possible. `OpenStage.EditAsync` makes one undo step of an edit, or takes it back when it fails halfway.
- `MapSession` holds the game and the open stage, and `EditorQueue` lets requests take turns.
- The standard output of the server belongs to the protocol. Everything else goes to the standard error output.
