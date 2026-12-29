import { createSignal } from 'solid-js'

export default function App() {
  const [count, setCount] = createSignal(0)
  return <button type="button" class="counter" onClick={() => setCount((count) => count + 1)}>Count is {count()}</button>
}
