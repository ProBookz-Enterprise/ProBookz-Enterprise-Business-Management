interface ImportMetaEnv {
  readonly VITE_API_URL?: string;
  readonly VITE_TEST_LOCALES?: string;
  readonly DEV: boolean;
}
interface ImportMeta {
  readonly env: ImportMetaEnv;
}
