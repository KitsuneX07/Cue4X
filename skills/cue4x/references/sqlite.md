# SQLite equality filters

To retrieve several IDs in one scan, repeat the same column. Results follow table order.

```sh
cue4x inspect "$db" --table terms --where id=5 --where id=7
```
