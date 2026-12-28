# SQLite searches

To locate text before exporting, gather the file IDs with `cue4x search --kind file --ext db --fields id` across pages. Save only the selected IDs as UTF-8, one per line. Run `cue4x inspect --ids-file databases.txt --find "target text"`. Check each status, keep hits from partial pages and repeat with the same list, text and `--cursor` from `next` until null. A failure or unstarted ID cannot establish absence. Follow up on the matching file ID with `--table` and `--find`.

On exit 6 check stderr for `cause.field`. For `--table` use `cue4x inspect "$db"` and copy the exact case from the returned schema. If the file is unavailable, table existence stays unknown.

To retrieve several IDs in one scan, repeat the same column. Results follow table order.

```sh
cue4x inspect "$db" --table terms --where id=5 --where id=7
```

Use `cue4x inspect "$db" --find-blob TEXT` for exact UTF-8 bytes (1–256 UTF-16 units) in BLOBs only. Optionally restrict with `--table` and `--columns`. Each matching row lists up to eight overlapping blobMatches in column and byte order with column, zero-based offset, contextOffset and hex (up to 16 surrounding bytes per side). Excess matches set truncated. Follow next for subsequent rows even on empty budget pages.

SQLite images above 67,108,864 bytes return database_too_large before reading the image. Single-ID diagnostics give actual and maximum bytes. Batch item errors include actualBytes, maxBytes and hint. Use `cue4x export "$db" --format raw --output ./original` to preserve the file.
