class ChatHistory extends HTMLElement {
  connectedCallback() {
    this.pinned = true
    this.update = () => {
      if (!this.isConnected) return
      const first = this.querySelector('article')
      const last = this.querySelector('article:last-of-type')
      if (this.first?.isConnected && first !== this.first) {
        this.scrollTop += this.first.offsetTop - this.firstTop
      } else if (this.pinned) this.scrollTop = this.scrollHeight
      this.first = first
      this.firstTop = first?.offsetTop
      if (last && this.pinned && !document.hidden && this.owner && this.seen !== last.dataset.message) {
        this.seen = last.dataset.message
        this.owner.invokeMethodAsync('Seen', this.seen).catch(() => { this.seen = null })
      }
    }
    this.viewport = () => {
      const room = this.closest('.messages')
      if (!room) return
      room.style.setProperty('--chat-height', (visualViewport.height - Math.max(0, room.getBoundingClientRect().top - visualViewport.offsetTop)) + 'px')
      this.update()
    }
    this.onscroll = () => {
      this.pinned = this.scrollHeight - this.scrollTop - this.clientHeight < 16
      if (this.pinned) this.update()
    }
    this.observer = new MutationObserver(this.update)
    this.observer.observe(this, { childList: true })
    this.resize = new ResizeObserver(this.update)
    this.resize.observe(this)
    document.addEventListener('visibilitychange', this.update)
    visualViewport.addEventListener('resize', this.viewport)
    this.viewport()
  }
  disconnectedCallback() {
    this.observer.disconnect()
    this.resize.disconnect()
    document.removeEventListener('visibilitychange', this.update)
    visualViewport.removeEventListener('resize', this.viewport)
  }
}
customElements.define('chat-history', ChatHistory)
window.MimukChat = { attach(el, owner) {
  if (!el?.isConnected) return
  el.owner = owner
  el.update()
} }
