# Wait for an async page

Save the top-level id from a submission such as `cue4x search --async` as job.

```sh
cue4x jobs result "$job" --wait --timeout 30
```

On job_pending (exit 4), read job.id and the last observed job.state from stderr and retry with the same ID and cursor. Check progress with `cue4x jobs status "$job"`. Follow resultNext with --cursor on this job. On exit 6 keep the page and inspect stderr.
