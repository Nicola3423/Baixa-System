export const environment: {
  production: boolean;
  apiGatewayUrl: string;
  devJwt: { secret: string; issuer: string; audience: string } | null;
} = {
  production: false,
  apiGatewayUrl: 'http://localhost:8080',
  devJwt: {
    secret: 'change-me-with-at-least-32-characters',
    issuer: 'korpo-auth',
    audience: 'korpo-services',
  },
};
