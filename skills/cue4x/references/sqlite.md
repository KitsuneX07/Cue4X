# SQLite equality filters

To retrieve several IDs in one scan, repeat the same column. Results follow table order.

```sh
cue4x inspect "$db" --table terms --where id=5 --where id=7
```

Use `cue4x inspect "$db" --find-blob TEXT` for exact UTF-8 bytes (1–256 UTF-16 units) in BLOBs only. Optionally restrict with `--table` and `--columns`. Each matching row lists up to eight overlapping blobMatches in column and byte order with column, zero-based offset, contextOffset and hex (up to 16 surrounding bytes per side). Excess matches set truncated. Follow next for subsequent rows even on empty budget pages.
