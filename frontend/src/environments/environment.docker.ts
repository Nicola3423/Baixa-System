export const environment: {
  production: boolean;
  apiGatewayUrl: string;
  devJwt: { secret: string; issuer: string; audience: string } | null;
} = {
  production: true,
  apiGatewayUrl: 'http://localhost:8080',
  devJwt: null,
};
