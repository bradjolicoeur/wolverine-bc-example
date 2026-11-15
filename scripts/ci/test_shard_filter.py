import re
import subprocess
import sys
from collections import Counter


BALANCED_SHARDS = 6
SHARDS = BALANCED_SHARDS + 1
ISOLATED_CLASS = "CoreBanking.Tests.FinanceJournalRecoveryTests"
shard = int(sys.argv[1])
if not 0 <= shard < SHARDS:
    raise ValueError(f"Shard must be between 0 and {SHARDS - 1}")

result = subprocess.run(
    [
        "dotnet", "test", "tests/CoreBanking.Tests/CoreBanking.Tests.csproj",
        "--configuration", "Release", "--no-build", "--no-restore",
        "--list-tests", "--nologo",
    ],
    text=True,
    capture_output=True,
)
if result.returncode:
    sys.stderr.write(result.stdout)
    sys.stderr.write(result.stderr)
    raise SystemExit(result.returncode)

classes = Counter()
for line in result.stdout.splitlines():
    if not line.startswith("    "):
        continue
    test = line.strip().split("(", 1)[0]
    if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*){2,}", test):
        raise ValueError(f"Cannot assign discovered test: {test}")
    classes[test.rsplit(".", 1)[0]] += 1

if not classes:
    raise ValueError("No CoreBanking tests were discovered")

for name in classes:
    for other in classes:
        if name != other and f"{name}." in f"{other}.":
            raise ValueError(f"Class filters would overlap: {name} and {other}")

buckets = [[] for _ in range(BALANCED_SHARDS)]
sizes = [0] * BALANCED_SHARDS
for name, count in sorted(classes.items(), key=lambda item: (-item[1], item[0])):
    index = min(range(BALANCED_SHARDS), key=lambda i: (sizes[i], i))
    buckets[index].append(name)
    sizes[index] += count

if ISOLATED_CLASS not in classes:
    raise ValueError(f"Expected recovery test class not found: {ISOLATED_CLASS}")
for index, bucket in enumerate(buckets):
    if ISOLATED_CLASS in bucket:
        bucket.remove(ISOLATED_CLASS)
        sizes[index] -= classes[ISOLATED_CLASS]
        break
buckets.append([ISOLATED_CLASS])
sizes.append(classes[ISOLATED_CLASS])

if not buckets[shard]:
    raise ValueError(f"Shard {shard} has no test classes")

parts = [[] for _ in range(1 if shard == BALANCED_SHARDS else 2)]
part_sizes = [0] * len(parts)
for name in sorted(buckets[shard], key=lambda name: (-classes[name], name)):
    index = min(range(len(parts)), key=lambda i: (part_sizes[i], i))
    parts[index].append(name)
    part_sizes[index] += classes[name]

for index, part in enumerate(parts):
    if not part:
        raise ValueError(f"Shard {shard}, part {index} has no test classes")
    print(f"Shard {shard}, part {index}: {part_sizes[index]} discovered test cases", file=sys.stderr)
    print("|".join(f"FullyQualifiedName~{name}." for name in part))
