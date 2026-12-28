# Review a large export

Save exact IDs in ids.txt, one per line. Use a fresh output directory and manifest.

```sh
cue4x export --ids-file ids.txt --format raw --output ./out --manifest rows.jsonl --summary
```

Compare succeeded and failed with the input count. Check errors and unavailable before retrying. Read failing JSONL rows for IDs, codes, hints and published artifacts. If manifest publication fails, save stdout items to reconcile files.

For an async export use the submission id as job.

```sh
cue4x jobs result "$job" --failed --limit 20
```

Repeat with --failed and --cursor using resultNext until null. Keep stdout on exit 6. Reconcile canceled work against jobs status and published members before resubmitting.
