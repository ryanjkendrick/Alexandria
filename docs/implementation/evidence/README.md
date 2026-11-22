# Evidence

Raw verifier logs that a gate cites and that no continuous-integration run holds, for example a
suite run on Windows against PostgreSQL in a container. One file per run, named
`<package>-<what>-<date>.log`, exactly as the tool printed it. Console output only: the result
files that `--logger trx` writes carry the name of the machine and of the account that ran them,
and are not committed.
