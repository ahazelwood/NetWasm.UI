const button = document.createElement('button')
button.type = 'button'
button.className = 'counter'
let count = 0
const show = () => { button.textContent = `Count is ${count}` }
button.addEventListener('click', () => { count++; show() })
show()
document.getElementById('app').append(button)
