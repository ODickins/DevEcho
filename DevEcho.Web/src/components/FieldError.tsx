import { Text } from '@radix-ui/themes'

export function FieldError({ errors }: { errors?: string[] }) {
  if (!errors?.length) return null
  return (
    <>
      {errors.map((e, i) => (
        <Text key={`${i}-${e}`} as="p" size="1" color="red" mt="1">{e}</Text>
      ))}
    </>
  )
}
