import { configure } from '@testing-library/react'

// Domyślna sekunda nie wystarcza, gdy komputer jest obciążony. Limit ma wykryć brak elementu, a nie wolną maszynę.
configure({ asyncUtilTimeout: 5000 })
