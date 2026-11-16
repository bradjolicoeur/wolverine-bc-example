import re
import subprocess
import sys
from collections import Counter


BALANCED_SHARDS = 6
SHARDS = BALANCED_SHARDS + 1
ISOLATED_CLASS = "CoreBanking.Tests.FinanceJournalRecoveryTests"
TEMPORARILY_EXCLUDED_CLASSES = (
    "CoreBanking.Tests.ProcessSlice7Tests",
    "CoreBanking.Tests.PartyProductProductionHttpTests",
    "CoreBanking.Tests.AccountTransactionTests",
    "CoreBanking.Tests.FinanceAccrualsProductionHttpTests",
    "CoreBanking.Tests.ProductAccountOpeningTests",
    "CoreBanking.Tests.MonthEndCapitalizationTests",
)


if len(sys.argv) not in (2, 3) or (
    len(sys.argv) == 3 and sys.argv[2] != "--full-suite"
):
    raise SystemExit(f"Usage: {sys.argv[0]} <shard 0-{SHARDS - 1}> [--full-suite]")

shard = int(sys.argv[1])
if not 0 <= shard < SHARDS:
    raise ValueError(f"Shard must be between 0 and {SHARDS - 1}")
full_suite = len(sys.argv) == 3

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

missing_exclusions = sorted(set(TEMPORARILY_EXCLUDED_CLASSES) - classes.keys())
if missing_exclusions:
    raise ValueError(
        f"Expected temporarily excluded test classes not found: {missing_exclusions}"
    )

for name in classes:
    for other in classes:
        if name != other and f"{name}." in f"{other}.":
            raise ValueError(f"Class filters would overlap: {name} and {other}")

if ISOLATED_CLASS not in classes:
    raise ValueError(f"Expected recovery test class not found: {ISOLATED_CLASS}")

excluded_classes = set() if full_suite else set(TEMPORARILY_EXCLUDED_CLASSES)
excluded_count = sum(classes[name] for name in excluded_classes)
if full_suite:
    print(
        f"FULL SUITE: no tests excluded; {sum(classes.values())} CoreBanking cases discovered.",
        file=sys.stderr,
    )
else:
    print(
        f"TEMPORARY AUTOMATIC-CI EXCLUSION: {excluded_count} discovered CoreBanking "
        f"cases in {len(excluded_classes)} explicit classes:",
        file=sys.stderr,
    )
    for name in TEMPORARILY_EXCLUDED_CLASSES:
        print(f"  {name}: {classes[name]} cases", file=sys.stderr)

selected_classes = {
    name: count for name, count in classes.items() if name not in excluded_classes
}
if len(selected_classes) < SHARDS:
    raise ValueError(f"Only {len(selected_classes)} selected classes for {SHARDS} shards")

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
