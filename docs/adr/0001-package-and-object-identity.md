# Scope object identity to the mounted data

Use the same mount version for standalone files and package selections. Resolve the full provider path before loading a package. Payload files participate in versioning and remain available to the package reader, even when they have no discoverable identity of their own.

An agent must be able to select the same object in a later process. [Package.GetExportIndex](https://github.com/FabianFG/CUE4Parse/blob/158f746974212528a4db518ffe7e2bbe10b30e83/CUE4Parse/UE4/Assets/Package.cs#L319-L330) returns the first matching name, and a patch can reorder exports. Use the effective package path and its [export slot](https://github.com/FabianFG/CUE4Parse/blob/158f746974212528a4db518ffe7e2bbe10b30e83/CUE4Parse/UE4/Assets/IPackage.cs) within a specific mount version. Reject stale selections so a retry cannot silently target a different slot after a detected update.

This trades permanent bookmarks for direct lookup without a persistent registry. Keep names available for rediscovery. The [CLI design](../cli.md#resource-identity) defines the public representation and the limits of change detection.
