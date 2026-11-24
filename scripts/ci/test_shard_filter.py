import re
import subprocess
import sys
from collections import Counter


BALANCED_SHARDS = 6
SHARDS = BALANCED_SHARDS + 1
ISOLATED_CLASS = "CoreBanking.Tests.FinanceJournalRecoveryTests"
DEDICATED_CLASSES = (
    "CoreBanking.Tests.ProcessSlice7Tests",
    "CoreBanking.Tests.PartyProductProductionHttpTests",
    "CoreBanking.Tests.AccountTransactionTests",
    "CoreBanking.Tests.FinanceAccrualsProductionHttpTests",
    "CoreBanking.Tests.ProductAccountOpeningTests",
    "CoreBanking.Tests.MonthEndCapitalizationTests",
)


if len(sys.argv) == 3 and sys.argv[1] == "--class":
    dedicated_class = sys.argv[2]
    if dedicated_class not in DEDICATED_CLASSES:
        raise SystemExit(f"Unknown dedicated test class: {dedicated_class}")
    shard = None
elif len(sys.argv) == 2:
    shard = int(sys.argv[1])
    if not 0 <= shard < SHARDS:
        raise ValueError(f"Shard must be between 0 and {SHARDS - 1}")
    dedicated_class = None
else:
    raise SystemExit(
        f"Usage: {sys.argv[0]} <shard 0-{SHARDS - 1}> | --class <fully-qualified-class>"
    )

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
    if re.fullmatch(r"[A-Za-z_][A-Za-z0-9]*\.[A-Za-z_][A-Za-z0-9]*", test):
        test = f"CoreBanking.Tests.{test}"
    if not re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*){2,}", test):
        raise ValueError(f"Cannot assign discovered test: {test}")
    classes[test.rsplit(".", 1)[0]] += 1

if not classes:
    raise ValueError("No CoreBanking tests were discovered")

missing_dedicated = sorted(set(DEDICATED_CLASSES) - classes.keys())
if missing_dedicated:
    raise ValueError(
        f"Expected dedicated test classes not found: {missing_dedicated}"
    )

for name in classes:
    for other in classes:
        if name != other and f"{name}." in f"{other}.":
            raise ValueError(f"Class filters would overlap: {name} and {other}")

if ISOLATED_CLASS not in classes:
    raise ValueError(f"Expected recovery test class not found: {ISOLATED_CLASS}")

if dedicated_class:
    print(
        f"Dedicated fresh-runner job: {dedicated_class} has "
        f"{classes[dedicated_class]} discovered test cases.",
        file=sys.stderr,
    )
    print(f"FullyQualifiedName~{dedicated_class}.")
    raise SystemExit(0)

dedicated_count = sum(classes[name] for name in DEDICATED_CLASSES)
print(
    f"Base shard set delegates {dedicated_count} discovered CoreBanking cases "
    f"to six dedicated fresh-runner jobs:",
    file=sys.stderr,
)
for name in DEDICATED_CLASSES:
    print(f"  {name}: {classes[name]} cases", file=sys.stderr)

selected_classes = {
    name: count for name, count in classes.items() if name not in DEDICATED_CLASSES
}
if len(selected_classes) < SHARDS:
    raise ValueError(f"Only {len(selected_classes)} base-shard classes for {SHARDS} shards")

buckets = [[] for _ in range(BALANCED_SHARDS)]
sizes = [0] * BALANCED_SHARDS
for name, count in sorted(selected_classes.items(), key=lambda item: (-item[1], item[0])):
    index = min(range(BALANCED_SHARDS), key=lambda i: (sizes[i], i))
    buckets[index].append(name)
    sizes[index] += count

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
for name in sorted(buckets[shard], key=lambda name: (-selected_classes[name], name)):
    index = min(range(len(parts)), key=lambda i: (part_sizes[i], i))
    parts[index].append(name)
    part_sizes[index] += selected_classes[name]

for index, part in enumerate(parts):
    if not part:
        raise ValueError(f"Shard {shard}, part {index} has no test classes")
    print(
        f"Shard {shard}, part {index}: {part_sizes[index]} selected test cases",
        file=sys.stderr,
    )
    print("|".join(f"FullyQualifiedName~{name}." for name in part))
