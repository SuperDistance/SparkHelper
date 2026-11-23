"""CUDA correctness check for GPU tuning experiments (undervolt / clock changes).

Usage: python gpu_verify.py <seconds> [--size 8192]
Runs for <seconds> and prints one line per check, then a final line:
  VERIFY OK <checks>            or            VERIFY FAIL <reason>

Two independent checks, because marginal voltage shows up as silent wrong results, not crashes:
  1. Determinism: the same large fp16 GEMM (fp32 accumulate) repeated must give bit-identical results.
  2. Reference: a 1024x1024 fp32 GEMM on the GPU must match a float64 CPU reference within tolerance.
Exit code 0 = OK, 1 = mismatch, 2 = CUDA error.
"""
import sys
import time

import torch


def main() -> int:
    secs = float(sys.argv[1]) if len(sys.argv) > 1 else 60
    size = int(sys.argv[sys.argv.index("--size") + 1]) if "--size" in sys.argv else 8192
    try:
        torch.backends.cuda.matmul.allow_tf32 = False
        torch.use_deterministic_algorithms(True, warn_only=True)
        g = torch.Generator(device="cuda").manual_seed(1234)
        a = torch.randn(size, size, device="cuda", dtype=torch.float16, generator=g)
        b = torch.randn(size, size, device="cuda", dtype=torch.float16, generator=g)
        golden = (a @ b).float()
        torch.cuda.synchronize()
        golden_sum = golden.double().sum().item()

        gc = torch.Generator().manual_seed(99)
        x = torch.randn(1024, 1024, dtype=torch.float64, generator=gc)
        y = torch.randn(1024, 1024, dtype=torch.float64, generator=gc)
        ref = x @ y
        xg, yg = x.float().cuda(), y.float().cuda()
        print("READY", flush=True)

        checks, t0 = 0, time.time()
        while time.time() - t0 < secs:
            for _ in range(5):
                out = (a @ b).float()
            torch.cuda.synchronize()
            if not torch.equal(out, golden):
                bad = (out != golden).sum().item()
                print(f"VERIFY FAIL determinism: {bad} elements differ (sum {out.double().sum().item():.6e} vs {golden_sum:.6e})", flush=True)
                return 1
            r = (xg @ yg).double().cpu()
            err = ((r - ref).abs() / (ref.abs() + 1.0)).max().item()
            if err > 1e-3:
                print(f"VERIFY FAIL reference: max relative error {err:.3e}", flush=True)
                return 1
            checks += 1
            print(f"CHECK {checks} ok (ref err {err:.2e})", flush=True)
        print(f"VERIFY OK {checks}", flush=True)
        return 0
    except RuntimeError as e:   # CUDA errors surface as RuntimeError in PyTorch
        print(f"VERIFY FAIL cuda: {e}", flush=True)
        return 2


if __name__ == "__main__":
    sys.exit(main())
