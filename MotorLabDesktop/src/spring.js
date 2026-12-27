// Exact underdamped response. Changing the target preserves position and velocity.
export function step(x, v, target, dt) {
  const damping = 11.5, frequency = 15.5
  const delta = x - target, b = (v + damping * delta) / frequency
  const decay = Math.exp(-damping * dt)
  const c = Math.cos(frequency * dt), s = Math.sin(frequency * dt)
  const offset = decay * (delta * c + b * s)
  const velocity = decay * frequency * (b * c - delta * s) - damping * offset
  return Math.abs(offset) < .045 && Math.abs(velocity) < .8
    ? [target, 0] : [target + offset, velocity]
}

// The thumb stretches most at cruising speed and relaxes smoothly at a reversal.
export function sliderTransform(center, velocity, width, base) {
  const speed = velocity / (width * 4.7)
  const length = width * (1 + .38 * speed ** 2 / (1 + speed ** 2))
  return 'translate3d(' + (center - length / 2) + 'px,0,0) scaleX(' + length/base + ')'
}
