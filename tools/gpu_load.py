"""Sustained GPU load for SparkHelper perftest (runs in WSL with a CUDA-enabled PyTorch).

Usage: python gpu_load.py <seconds>
Prints one line per ~2 s:  TFLOPS <value>   and a final line:  DONE <avg_tflops>
"""
import sys
import time

import torch

secs = float(sys.argv[1]) if len(sys.argv) > 1 else 30
n = 8192
a = torch.randn(n, n, device="cuda", dtype=torch.float16)
b = torch.randn(n, n, device="cuda", dtype=torch.float16)
for _ in range(3):
    a @ b
torch.cuda.synchronize()
print("READY", flush=True)

t_start = time.time()
total = 0
window_t, window_n = time.time(), 0
while time.time() - t_start < secs:
    for _ in range(5):
        a @ b
    torch.cuda.synchronize()
    total += 5
    window_n += 5
    now = time.time()
    if now - window_t >= 2:
        print(f"TFLOPS {2 * n**3 * window_n / (now - window_t) / 1e12:.2f}", flush=True)
        window_t, window_n = now, 0
elapsed = time.time() - t_start
print(f"DONE {2 * n**3 * total / elapsed / 1e12:.2f}", flush=True)
