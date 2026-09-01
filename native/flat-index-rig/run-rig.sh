#!/bin/bash
# flat-index-rig: Rust vs C# на ідентичному плоскому layout.
# Протокол: rust gen -> rust bench -> cs bench -> байт-в-байт звірка відповідей.
set -e
cd "$(dirname "$0")"
export PATH="$HOME/.cargo/bin:$PATH"

echo "=== build"
cargo build --release -q
dotnet build cs-twin/FlatIndexRig.csproj -c Release --nologo -v q 2>&1 | grep -E "error|warning CS" && exit 1 || true

echo "=== gen (canonical bytes)"
./target/release/flat-index-rig gen data/genome.bin data/queries.bin

echo "=== rust bench"
RUST_OUT=$(./target/release/flat-index-rig bench data/genome.bin data/queries.bin data/rust-answers.bin)
echo "$RUST_OUT"

echo "=== cs bench (same bytes)"
CS_OUT=$(dotnet cs-twin/bin/Release/net9.0/FlatIndexRig.dll bench data/genome.bin data/queries.bin data/cs-answers.bin)
echo "$CS_OUT"

echo "=== answer parity (rust vs cs)"
if cmp -s data/rust-answers.bin data/cs-answers.bin; then
  echo "PARITY=OK (byte-identical answers)"
else
  echo "PARITY=FAILED"
  exit 1
fi
