# Hands a compiled snippet to the running test game and prints the answer. Usage: send.py folder client|server snippet.dll [timeout in seconds]
import os, sys, time
box, side, dll, limit = sys.argv[1], sys.argv[2], sys.argv[3], float(sys.argv[4]) if len(sys.argv) > 4 else 60
name = os.path.join(box, str(os.getpid()))
with open(name + ".tmp", "w") as f: f.write(dll)
os.rename(name + ".tmp", name + "." + side)
end = time.time() + limit
while time.time() < end:
    if os.path.exists(name + ".res"):
        with open(name + ".res", encoding="utf-8") as f: print(f.read().rstrip("\n"))
        os.remove(name + ".res")
        sys.exit(0)
    time.sleep(0.05)
if os.path.exists(name + "." + side): os.remove(name + "." + side)
sys.exit("no answer from the test game")
