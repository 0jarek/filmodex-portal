// Strona „Brak połączenia”. Nic nie importuje, żeby przeglądarka nie przechowywała plików aplikacji.
const saved = localStorage.getItem('language')
document.documentElement.lang = saved === 'pl' || saved === 'en' ? saved : navigator.language.startsWith('pl') ? 'pl' : 'en'
// Adres został ten, który ktoś otwierał, więc ponowna próba wraca w to samo miejsce.
document.querySelector('button')!.addEventListener('click', () => window.location.reload())
window.addEventListener('online', () => window.location.reload())

export {}
