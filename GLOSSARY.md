# Cue4X

An agent explores a game's resources to find a particular object, understand it, or save a usable copy.

## Language

**Game profile**:
A saved choice of game data, **Parser preset** and settings for one installation or build. Several profiles can use the same preset.
_Avoid_: Project, session

**Parser preset**:
A set of parsing defaults for an Unreal Engine version or a particular game. A game-specific preset can account for differences from the game's base engine version.
_Avoid_: Game profile, installed game

**Version override**:
A game-specific adjustment to a **Parser preset**, such as a custom serialization version or a rule for interpreting a map's keys and values.

**Type mapping**:
Information that identifies property names and types when a **Package** omits them. The correct mapping can depend on the game build.

**Mount**:
The set of resources made available from a **Game profile**. Some archives may be unavailable even when others open successfully.

**Standalone file**:
A visible mounted file that the provider classifies as neither a **Package** nor a package payload. It has a path identity and no export slots.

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
