// Exact underdamped response. Changing the target preserves position and velocity.
export function step(x, v, target, dt) {
  const damping = 18, frequency = 16
  const delta = x - target, b = (v + damping * delta) / frequency
  const decay = Math.exp(-damping * dt)
  const c = Math.cos(frequency * dt), s = Math.sin(frequency * dt)
  const offset = decay * (delta * c + b * s)
  const velocity = decay * frequency * (b * c - delta * s) - damping * offset
  return Math.abs(offset) < .045 && Math.abs(velocity) < .8
    ? [target, 0] : [target + offset, velocity]
}

