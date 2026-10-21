// NsHost sample script. The host calls tick() every 200 ms (the netstandard2.1 Jint has no setInterval).
// Keep the line numbers: tests and debugger walkthroughs set a breakpoint on line 6.
function sumTo(n) {
  let total = 0;                 // line 4
  for (let i = 1; i <= n; i++) { // line 5
    total += i;                  // line 6  <- breakpoint target
  }
  const label = "sum=" + total;  // line 8
  return label;                  // line 9
}

var tickCount = 0;
function tick() {
  tickCount++;
  const r = sumTo(3 + tickCount);
  if (tickCount % 10 === 0) console.log("tick", tickCount, r);
  return r;
}
