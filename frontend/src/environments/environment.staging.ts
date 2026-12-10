export const environment: {
  production: boolean;
  apiGatewayUrl: string;
  devJwt: { secret: string; issuer: string; audience: string } | null;
} = {
  production: true,
  apiGatewayUrl: 'https://korp-api-gateway-staging.fly.dev',
  devJwt: null,
};
