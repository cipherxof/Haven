# HavenStudio - MGS4 Stage Editor

A utility that allows you to edit stages for all games running on the MGS4 engine.

**Supported Games**
- Metal Gear Solid 4
- Metal Gear Online 2
- Metal Gear Arcade

<img width="2136" height="1158" alt="image" src="https://github.com/user-attachments/assets/ee34b060-ecbb-406d-ad2b-f1d978d059a5" />

# Using it

- **Game folder**: choose it on the start screen or in *File > Preferences*. The *Game* tab then lists every stage and file. Stages have to be unpacked.
- **Adding objects**: *Add object* (Ctrl+P) opens a strip with 3D previews of the models in this stage and in the whole game. Drag one into the view, or double-click it. The command is added to the script that already places the stage's objects, or to the proc you choose under *Add to*.
- **Models from other stages**: HavenStudio copies the model and its textures into the open stage when you place it. The original files are kept, and *File > Restore original files* brings them back.
- **Moving things**: select an object, effect, light or navigation node and drag an arrow to move it along one axis, a square to move it along two, or the object itself to move it over the ground.
- **Scripts**: the *Scripting* mode edits GCL as text, with the names, colours and snippets of the VS Code extension [Metal Gear GCL](https://marketplace.visualstudio.com/items?itemName=zoft123.metal-gear-gcl). A version is built in, and *Preferences* can install a newer one.

# Credits

- GhzGangster and Jayveer for their various GCX and MDN projects
- Zoft for his dictionary contributions and the Metal Gear GCL extension
- TrikzMe for some LT3 reverse engineering
