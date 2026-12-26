# Working on maps with agents

`HavenStudio.Mcp` is a server for the [Model Context Protocol](https://modelcontextprotocol.io). It lets an agent such as
Claude Code open a stage, look around in it, change it and save it. The agent uses the editors of Haven, so its edits are
checked, undone and saved exactly as yours.

## Setting it up

```sh
dotnet publish HavenStudio.Mcp -c Release -o ~/haven-mcp
claude mcp add haven -- dotnet ~/haven-mcp/HavenStudio.Mcp.dll
```

Other clients need the same command, `dotnet` with the full path of `HavenStudio.Mcp.dll`. They start the server
themselves and talk to it over its standard streams.

The server and Haven should be built from the same version. Publish the server again after an update.

## In the open window, or in the background

**When Haven is open, the agent works in its window**, on the stage that you have open. You see every edit at once, it is
a step in your undo history, and it is saved with **Save map** or by the agent. The status bar shows which agent is
connected. While it edits, the window does not take clicks and keys, so that your edits and its edits cannot get mixed up.
With several windows, it takes the one that was used last.

An agent cannot throw away your unsaved changes: opening another stage in the window is refused until they are saved.

**File → Preferences → Let agents work in this window** turns this off. Only programs of your own user account can
connect.

**Without a window, the agent works in the background**, on its own copy of the editors. Nobody sees its edits until it
saves them, and what is not saved is lost when the server stops. The server reads the game and the game folder from
Haven's preferences then, and never changes them. An agent can also choose this while Haven is open, with
`open_stage where="background"`.

## What an agent can do

| Tools | For |
| --- | --- |
| `list_stages`, `open_stage`, `get_stage`, `save_stage` | Finding, opening and saving a stage |
| `check_map` | Finding mistakes in the stage, as **Check the map…** does |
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

- **Nothing is written before `save_stage`** or **Save map**.
- Haven keeps the originals of stages inside the game folder before their first change. **Restore original files…** in
  Haven or `restore_files` brings them back. Work on a copy of any other stage.
- **Encrypted stages** of Metal Gear Online 2 open like any other and are saved encrypted. The key is made of the name of
  the stage. Keep that name for the folder of a copy, or keep the `.geom` file that is named after the stage.
- **Metal Gear Online 2 keeps updated files apart**, in `o/dl/p/stage` instead of `o/stage`. Either folder opens both as
  one stage. The list `o/dl/.p` says which files the game takes from the update. Haven shows and changes only the copy that
  the game uses, and puts new files in `o/stage`. To copy such a stage, copy both folders and the list.
- `save_stage` refuses to overwrite a file that another program changed since the stage was opened. **Save map** checks
  that only for textures, models and other files that an agent replaced as a whole.
- A script edit clears the undo history and gives all objects new ids. So does replacing the open script, GEOM, lights or
  navigation as a whole.
- `generate_navigation` gives nodes only to the largest connected area with even floors. On rough ground these can be
  very few.

## How it is built

- The tools are in `HavenStudio/Mcp`, because the window uses them as well. The classes in `Tools` throw a
  `ToolException` with a text for the agent when something is not possible. `OpenStage.EditAsync` makes one undo step of
  an edit, or takes it back when it fails halfway.
- `MapSession` holds the game and the open stage of one agent. `EditorQueue` lets the calls of all agents take turns.
- `WindowHost` serves the tools in the window, over a pipe. `WindowRegistration` leaves a file for each window in the
  `windows` folder next to Haven's preferences, where servers find it.
- `HavenStudio.Mcp` is the program that agents start. `WindowRouter` passes a call on to a window or runs it there.
  `EditorThread` runs the editors when there is no window.
- The standard output of the server belongs to the protocol. Everything else goes to the standard error output.
