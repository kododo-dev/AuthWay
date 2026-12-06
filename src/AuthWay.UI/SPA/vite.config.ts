import { defineConfig } from 'vite'
import react from '@vitejs/plugin-react'
import { wayModule } from '@kododo-dev/way-shell/vite'

// `npm run build`: src/way.tsx as a Way.Shell module (dist/way.js, dist/way.css), embedded by AuthWay.UI.
// `npm run dev`: src/main.tsx with the module in WayDevHost; the API goes to the demo app (dotnet run in
// AuthWay.Demo.Web).
export default defineConfig({
  plugins: [react(), wayModule()],
  server: { proxy: { '/auth/api': process.env.AUTHWAY_BACKEND ?? 'http://localhost:5093' } },
})
