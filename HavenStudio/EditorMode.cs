namespace HavenStudio;

/// <summary>The editor's top-level modes, in title bar order.</summary>
public enum EditorMode
{
    Scene,
    Collision,
    Lighting,
    Navigation,
    Scripting
}

public enum ViewportShading
{
    Shaded,
    Wireframe,
    GameLighting,
    Textures,
    Normals,
    VertexColors,
    Light
}

/// <summary>What a left click in the viewport does.</summary>
public enum MapTool
{
    Select,
    ConnectNode,
    RouteTo
}
