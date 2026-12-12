export const environment: {
  production: boolean;
  apiGatewayUrl: string;
  devJwt: { secret: string; issuer: string; audience: string } | null;
} = {
  production: true,
  apiGatewayUrl: 'https://ca-korpo-gateway-staging.brazilsouth.azurecontainerapps.io',
  devJwt: null,
};
