# Cue4X

An agent explores a game's resources to find a particular object, understand it, or save a usable copy.

## Language

**Game profile**:
The choice of game data and the settings needed to interpret it.
_Avoid_: Project, session

**Mount**:
The set of resources made available from a **Game profile**. Some archives may be unavailable even when others open successfully.

**Package**:
A unit of Unreal Engine content, such as a map, that can contain multiple **Objects**. A package and its associated bulk data form one unit for discovery.
_Avoid_: Asset when the distinction between a package and an object matters

**Object**:
An individual Unreal export within a **Package**, such as a texture. Distinct objects can share a short name.
_Avoid_: File, export file

**Property**:
A named value on an **Object**. A property can contain structured values, collections, or **References**.

**Reference**:
A directed link to a **Package** or **Object**. A package dependency alone does not identify the property or object responsible for the link.

**Artifact**:
A file written by Cue4X, such as a PNG decoded from a texture **Object**.
_Avoid_: Package export
