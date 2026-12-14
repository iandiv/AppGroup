import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import tailwindcss from '@tailwindcss/vite'

// Served from https://iandiv.github.io/AppGroup/
export default defineConfig({
  base: '/AppGroup/',
  plugins: [react(), tailwindcss()],
})
