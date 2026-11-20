#!/usr/bin/env python3
"""Minimal PyTorch/MPS smoke test for the Jev/JEPA training stack.

No downloads: the Jev mode builds a tiny randomly-initialised GPT-2 with LoRA;
the JEPA mode builds a tiny slot-transformer with an EMA target encoder.

Usage:
  python3 experiments/learned-search/smoke_mps.py --mode both --steps 20
  python3 experiments/learned-search/smoke_mps.py --mode jepa --dtype fp16

Install:
  pip install -r experiments/learned-search/requirements-train.txt
"""

from __future__ import annotations

import argparse
import copy
import time

import torch
import torch.nn as nn


def pick_device() -> torch.device:
    if not torch.backends.mps.is_available():
        raise SystemExit(
            "MPS is not available. Check that this is an Apple Silicon Mac and "
            "that PyTorch was installed with MPS support."
        )
    return torch.device("mps")


def memory_mb() -> float:
    try:
        return torch.mps.current_allocated_memory() / (1024 * 1024)
    except Exception:
        return 0.0


class TinyJepa(nn.Module):
    """Slot-transformer JEPA: context encoder + EMA target + predictor."""

    def __init__(self, dim: int = 128, layers: int = 4, heads: int = 8, tokens: int = 256):
        super().__init__()
        self.tokens = tokens
        self.position = nn.Parameter(torch.randn(1, tokens, dim) * 0.02)
        layer = nn.TransformerEncoderLayer(
            d_model=dim,
            nhead=heads,
            dim_feedforward=4 * dim,
            # MPS SDPA does not support dropout in this PyTorch version;
            # keep it 0 for the smoke (and for the first real JEPA runs).
            dropout=0.0,
            activation="gelu",
            batch_first=True,
            norm_first=True,
        )
        self.encoder = nn.TransformerEncoder(layer, num_layers=layers)
        self.predictor = nn.Sequential(
            nn.Linear(dim, dim),
            nn.GELU(),
            nn.Linear(dim, dim),
        )
        self.target = copy.deepcopy(self.encoder)
        for parameter in self.target.parameters():
            parameter.requires_grad_(False)

    def forward(self, x: torch.Tensor, mask: torch.Tensor) -> torch.Tensor:
        context = x.clone()
        context[mask] = 0.0
        context = self.encoder(context)
        prediction = self.predictor(context)
        with torch.no_grad():
            target = self.target(x)
        return nn.functional.smooth_l1_loss(prediction[mask], target[mask])

    @torch.no_grad()
    def ema_update(self, momentum: float = 0.99) -> None:
        for source, target in zip(self.encoder.parameters(), self.target.parameters()):
            target.mul_(momentum).add_(source, alpha=1.0 - momentum)


def run_jepa(device: torch.device, args: argparse.Namespace) -> None:
    print("\n[JEPA] tiny slot-transformer")
    model = TinyJepa(dim=args.dim, layers=args.layers, heads=args.heads, tokens=args.tokens).to(device)
    optimizer = torch.optim.AdamW(model.parameters(), lr=1e-3, weight_decay=0.05)
    mask = torch.zeros(args.batch, args.tokens, dtype=torch.bool, device=device)
    mask[:, : max(1, args.tokens // 4)] = True

    model.train()
    start = time.perf_counter()
    for step in range(1, args.steps + 1):
        x = torch.randn(args.batch, args.tokens, args.dim, device=device)
        loss = model(x, mask)
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        torch.nn.utils.clip_grad_norm_(model.parameters(), 1.0)
        optimizer.step()
        model.ema_update()
        if step == 1 or step % 5 == 0 or step == args.steps:
            print(f"  step {step:3d} loss={loss.item():.4f} mem={memory_mb():.0f} MB")
    torch.mps.synchronize()
    elapsed = time.perf_counter() - start
    tokens = args.steps * args.batch * args.tokens
    print(f"  {tokens / elapsed:,.0f} tokens/s  elapsed={elapsed:.2f}s  mem={memory_mb():.0f} MB")
    del model, optimizer, mask
    torch.mps.empty_cache()


def run_jev(device: torch.device, args: argparse.Namespace) -> None:
    print("\n[JEV] tiny GPT-2 + LoRA + 13-way decision head")
    try:
        from peft import LoraConfig, get_peft_model
        from transformers import GPT2Config, GPT2Model
    except ImportError as exc:
        print(f"  skipped: {exc}. Install requirements-train.txt.")
        return

    config = GPT2Config(
        vocab_size=1000,
        n_positions=args.tokens,
        n_embd=args.dim,
        n_layer=2,
        n_head=args.heads,
        bos_token_id=0,
        eos_token_id=0,
    )
    model = GPT2Model(config).to(device)
    lora = LoraConfig(
        r=8,
        lora_alpha=16,
        lora_dropout=0.05,
        target_modules=["c_attn"],
        fan_in_fan_out=True,  # GPT-2 uses Conv1D, not nn.Linear
        task_type="FEATURE_EXTRACTION",
    )
    model = get_peft_model(model, lora).to(device)
    head = nn.Linear(config.n_embd, 13).to(device)
    optimizer = torch.optim.AdamW(
        [p for p in model.parameters() if p.requires_grad] + list(head.parameters()),
        lr=1e-3,
    )

    model.train()
    head.train()
    start = time.perf_counter()
    for step in range(1, args.steps + 1):
        input_ids = torch.randint(0, config.vocab_size, (args.batch, args.tokens), device=device)
        hidden = model(input_ids=input_ids).last_hidden_state[:, -1]
        logits = head(hidden)
        labels = torch.randint(0, 13, (args.batch,), device=device)
        loss = nn.functional.cross_entropy(logits, labels)
        optimizer.zero_grad(set_to_none=True)
        loss.backward()
        torch.nn.utils.clip_grad_norm_(
            [p for p in model.parameters() if p.requires_grad] + list(head.parameters()), 1.0
        )
        optimizer.step()
        if step == 1 or step % 5 == 0 or step == args.steps:
            print(f"  step {step:3d} loss={loss.item():.4f} mem={memory_mb():.0f} MB")
    torch.mps.synchronize()
    elapsed = time.perf_counter() - start
    tokens = args.steps * args.batch * args.tokens
    print(f"  {tokens / elapsed:,.0f} tokens/s  elapsed={elapsed:.2f}s  mem={memory_mb():.0f} MB")
    del model, head, optimizer
    torch.mps.empty_cache()


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--mode", choices=["jepa", "jev", "both"], default="both")
    parser.add_argument("--steps", type=int, default=20)
    parser.add_argument("--batch", type=int, default=8)
    parser.add_argument("--tokens", type=int, default=256)
    parser.add_argument("--dim", type=int, default=128)
    parser.add_argument("--layers", type=int, default=4)
    parser.add_argument("--heads", type=int, default=8)
    parser.add_argument("--dtype", choices=["fp32", "fp16"], default="fp32")
    args = parser.parse_args()

    device = pick_device()
    print(f"torch={torch.__version__} device={device} mps={torch.backends.mps.is_available()}")
    print(f"dtype={args.dtype}  (fp16 autocast is tested in the real training script)")
    if args.mode in ("jepa", "both"):
        run_jepa(device, args)
    if args.mode in ("jev", "both"):
        run_jev(device, args)
    print("\nSMOKE OK")


if __name__ == "__main__":
    main()
